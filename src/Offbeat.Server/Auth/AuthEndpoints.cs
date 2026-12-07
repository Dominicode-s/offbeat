using System;
using System.Net;
using System.Net.Http;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Offbeat.Server.Auth
{
    /// <summary>A signed-in player, as the API describes them.</summary>
    public sealed record PlayerInfo(long Id, long OsuId, string Username, string? Country, int? GlobalRank);

    public sealed record StartResponse(string LoginId, string AuthorizeUrl, int PollIntervalSeconds, int ExpiresInSeconds);

    public sealed record PollRequest(string LoginId);

    /// <summary>"pending", "complete" (with the session token and player, given once) or "failed" (with why).</summary>
    public sealed record PollResponse(string Status, string? SessionToken = null, PlayerInfo? Player = null, string? Error = null);

    /// <summary>
    /// osu! sign-in for a desktop app with one registered callback: the client starts a login and opens osu! in the
    /// browser; osu! sends the player back to this server's callback; the client, polling with a secret only it knows,
    /// collects a session token. The osu! client secret never leaves the server, and osu!'s own token is revoked once the
    /// player's identity is known.
    /// </summary>
    internal static partial class AuthEndpoints
    {
        public static readonly TimeSpan LOGIN_LIFETIME = TimeSpan.FromMinutes(10);
        public static readonly TimeSpan SESSION_LIFETIME = TimeSpan.FromDays(180);
        public const int POLL_INTERVAL_SECONDS = 2;

        public static void Map(IEndpointRouteBuilder app)
        {
            app.MapPost("/v1/auth/start", start).RequireRateLimiting(RateLimits.AUTH_START);
            app.MapGet("/v1/auth/callback", callback).RequireRateLimiting(RateLimits.AUTH_START);
            app.MapPost("/v1/auth/poll", poll).RequireRateLimiting(RateLimits.AUTH_POLL);
            app.MapGet("/v1/me", me);
            app.MapPost("/v1/auth/logout", logout);
        }

        private static async Task<IResult> start(NpgsqlDataSource database, IOptions<ServerOptions> options, CancellationToken cancellation)
        {
            if (!options.Value.SignInConfigured)
                return Results.Problem("Sign-in isn't set up on this server.", statusCode: StatusCodes.Status503ServiceUnavailable);

            string loginId = Secrets.New();
            string state = Secrets.New();

            // (One statement per command: Npgsql's positional parameters don't allow several.)
            await using (var cleanup = database.CreateCommand("DELETE FROM login_attempts WHERE expires_at < now()"))
                await cleanup.ExecuteNonQueryAsync(cancellation).ConfigureAwait(false);

            await using (var command = database.CreateCommand("INSERT INTO login_attempts (id_hash, state, expires_at) VALUES ($1, $2, now() + $3)"))
            {
                command.Parameters.Add(new NpgsqlParameter { Value = Secrets.Hash(loginId) });
                command.Parameters.Add(new NpgsqlParameter { Value = state });
                command.Parameters.Add(new NpgsqlParameter { Value = LOGIN_LIFETIME });
                await command.ExecuteNonQueryAsync(cancellation).ConfigureAwait(false);
            }

            return Results.Ok(new StartResponse(loginId, OsuApi.AuthorizeUrl(options.Value, state), POLL_INTERVAL_SECONDS, (int)LOGIN_LIFETIME.TotalSeconds));
        }

        /// <summary>Where osu! sends the player back. Shows a plain page telling them to go back to Offbeat.</summary>
        private static async Task<IResult> callback(string? code, string? state, string? error, NpgsqlDataSource database, IOsuApi osu,
                                                    ILogger<Program> logger, CancellationToken cancellation)
        {
            if (string.IsNullOrEmpty(state))
                return page(HttpStatusCode.BadRequest, "That sign-in link isn't complete. Start again from Offbeat.");

            // Find the attempt first: a state we didn't issue (or one that's expired or used) gets nothing.
            long? attempt = await findOpenAttempt(database, state, cancellation).ConfigureAwait(false);
            if (attempt == null)
                return page(HttpStatusCode.BadRequest, "That sign-in has expired or was already used. Start again from Offbeat.");

            if (!string.IsNullOrEmpty(error) || string.IsNullOrEmpty(code))
            {
                await fail(database, state, error == "access_denied" ? "You cancelled the sign-in." : "osu! didn't sign you in.", cancellation).ConfigureAwait(false);
                return page(HttpStatusCode.OK, "Sign-in cancelled. You can close this tab.");
            }

            OsuUser user;
            try
            {
                string token = await osu.ExchangeCodeAsync(code, cancellation).ConfigureAwait(false);
                try
                {
                    user = await osu.GetMeAsync(token, cancellation).ConfigureAwait(false);
                }
                finally
                {
                    await revokeQuietly(osu, token, logger).ConfigureAwait(false);
                }
            }
            catch (HttpRequestException e)
            {
                logSignInFailed(logger, e);
                await fail(database, state, "osu! couldn't be reached to finish signing in. Try again.", cancellation).ConfigureAwait(false);
                return page(HttpStatusCode.BadGateway, "osu! couldn't be reached to finish signing in. Start again from Offbeat.");
            }

            await using (var command = database.CreateCommand("""
                WITH player AS (
                    INSERT INTO users (osu_id, username, country, global_rank) VALUES ($1, $2, $3, $4)
                    ON CONFLICT (osu_id) DO UPDATE SET username = excluded.username, country = excluded.country,
                                                       global_rank = excluded.global_rank, last_seen = now()
                    RETURNING id, banned
                )
                UPDATE login_attempts SET user_id = (SELECT id FROM player),
                                          error = CASE WHEN (SELECT banned FROM player) THEN 'This account can''t sign in.' END
                WHERE state = $5 AND user_id IS NULL AND error IS NULL AND expires_at > now()
                """))
            {
                command.Parameters.Add(new NpgsqlParameter { Value = user.Id });
                command.Parameters.Add(new NpgsqlParameter { Value = user.Username });
                command.Parameters.Add(new NpgsqlParameter { Value = (object?)user.CountryCode ?? DBNull.Value });
                command.Parameters.Add(new NpgsqlParameter { Value = (object?)user.GlobalRank ?? DBNull.Value });
                command.Parameters.Add(new NpgsqlParameter { Value = state });
                await command.ExecuteNonQueryAsync(cancellation).ConfigureAwait(false);
            }

            return page(HttpStatusCode.OK, $"Signed in as {user.Username}. You can close this tab and go back to Offbeat.");
        }

        /// <summary>The client's poll. Hands over a new session token exactly once, then the attempt is gone.</summary>
        private static async Task<IResult> poll(PollRequest request, NpgsqlDataSource database, CancellationToken cancellation)
        {
            if (string.IsNullOrEmpty(request.LoginId) || request.LoginId.Length > 100)
                return Results.BadRequest();

            await using var connection = await database.OpenConnectionAsync(cancellation).ConfigureAwait(false);
            await using var transaction = await connection.BeginTransactionAsync(cancellation).ConfigureAwait(false);

            long? userId;
            string? error;

            await using (var command = new NpgsqlCommand(
                             "SELECT user_id, error FROM login_attempts WHERE id_hash = $1 AND expires_at > now() FOR UPDATE", connection, transaction))
            {
                command.Parameters.Add(new NpgsqlParameter { Value = Secrets.Hash(request.LoginId) });
                await using var reader = await command.ExecuteReaderAsync(cancellation).ConfigureAwait(false);
                if (!await reader.ReadAsync(cancellation).ConfigureAwait(false))
                    return Results.NotFound(new PollResponse("expired", Error: "This sign-in has expired. Start again."));

                userId = reader.IsDBNull(0) ? null : reader.GetInt64(0);
                error = reader.IsDBNull(1) ? null : reader.GetString(1);
            }

            if (userId == null && error == null)
                return Results.Ok(new PollResponse("pending"));

            // Finished either way: the attempt is used up.
            await using (var delete = new NpgsqlCommand("DELETE FROM login_attempts WHERE id_hash = $1", connection, transaction))
            {
                delete.Parameters.Add(new NpgsqlParameter { Value = Secrets.Hash(request.LoginId) });
                await delete.ExecuteNonQueryAsync(cancellation).ConfigureAwait(false);
            }

            if (error != null)
            {
                await transaction.CommitAsync(cancellation).ConfigureAwait(false);
                return Results.Ok(new PollResponse("failed", Error: error));
            }

            string session = Secrets.New();
            PlayerInfo player;

            await using (var create = new NpgsqlCommand("INSERT INTO sessions (token_hash, user_id, expires_at) VALUES ($1, $2, now() + $3)", connection, transaction))
            {
                create.Parameters.Add(new NpgsqlParameter { Value = Secrets.Hash(session) });
                create.Parameters.Add(new NpgsqlParameter { Value = userId!.Value });
                create.Parameters.Add(new NpgsqlParameter { Value = SESSION_LIFETIME });
                await create.ExecuteNonQueryAsync(cancellation).ConfigureAwait(false);
            }

            await using (var read = new NpgsqlCommand("SELECT id, osu_id, username, country, global_rank FROM users WHERE id = $1", connection, transaction))
            {
                read.Parameters.Add(new NpgsqlParameter { Value = userId.Value });
                await using var reader = await read.ExecuteReaderAsync(cancellation).ConfigureAwait(false);
                await reader.ReadAsync(cancellation).ConfigureAwait(false);
                player = ReadPlayer(reader);
            }

            await transaction.CommitAsync(cancellation).ConfigureAwait(false);
            return Results.Ok(new PollResponse("complete", session, player));
        }

        private static async Task<IResult> me(HttpContext context, NpgsqlDataSource database, CancellationToken cancellation)
        {
            var player = await Sessions.AuthenticateAsync(context, database, cancellation).ConfigureAwait(false);
            return player == null ? Results.Unauthorized() : Results.Ok(player);
        }

        private static async Task<IResult> logout(HttpContext context, NpgsqlDataSource database, CancellationToken cancellation)
        {
            if (Sessions.BearerToken(context) is not string token)
                return Results.Unauthorized();

            await using var command = database.CreateCommand("DELETE FROM sessions WHERE token_hash = $1");
            command.Parameters.Add(new NpgsqlParameter { Value = Secrets.Hash(token) });
            await command.ExecuteNonQueryAsync(cancellation).ConfigureAwait(false);
            return Results.NoContent();
        }

        internal static PlayerInfo ReadPlayer(NpgsqlDataReader r) => new PlayerInfo(
            r.GetInt64(0), r.GetInt64(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetString(3), r.IsDBNull(4) ? null : r.GetInt32(4));

        private static async Task<long?> findOpenAttempt(NpgsqlDataSource database, string state, CancellationToken cancellation)
        {
            await using var command = database.CreateCommand(
                "SELECT 1 FROM login_attempts WHERE state = $1 AND user_id IS NULL AND error IS NULL AND expires_at > now()");
            command.Parameters.Add(new NpgsqlParameter { Value = state });
            return await command.ExecuteScalarAsync(cancellation).ConfigureAwait(false) is int found ? found : null;
        }

        private static async Task fail(NpgsqlDataSource database, string state, string error, CancellationToken cancellation)
        {
            await using var command = database.CreateCommand("UPDATE login_attempts SET error = $2 WHERE state = $1 AND user_id IS NULL AND error IS NULL");
            command.Parameters.Add(new NpgsqlParameter { Value = state });
            command.Parameters.Add(new NpgsqlParameter { Value = error });
            await command.ExecuteNonQueryAsync(cancellation).ConfigureAwait(false);
        }

        private static async Task revokeQuietly(IOsuApi osu, string token, ILogger logger)
        {
            try
            {
                await osu.RevokeAsync(token, CancellationToken.None).ConfigureAwait(false);
            }
            catch (HttpRequestException e)
            {
                // It expires by itself within a day; not worth failing the sign-in over.
                logRevokeFailed(logger, e);
            }
        }

        /// <summary>A plain page for the browser. The message is ours (or osu!'s username), HTML-encoded.</summary>
        private static IResult page(HttpStatusCode status, string message) => Results.Content(
            $"<!doctype html><meta charset=utf-8><title>Offbeat</title>"
            + "<body style=\"font:16px system-ui;background:#131211;color:#ECE6DC;display:grid;place-items:center;height:90vh\">"
            + $"<p>{WebUtility.HtmlEncode(message)}</p>",
            "text/html; charset=utf-8",
            statusCode: (int)status);

        [LoggerMessage(Level = LogLevel.Warning, Message = "An osu! sign-in couldn't be finished.")]
        private static partial void logSignInFailed(ILogger logger, Exception e);

        [LoggerMessage(Level = LogLevel.Information, Message = "Couldn't revoke an osu! access token after sign-in.")]
        private static partial void logRevokeFailed(ILogger logger, Exception e);
    }

    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonSerializable(typeof(StartResponse))]
    [JsonSerializable(typeof(PollRequest))]
    [JsonSerializable(typeof(PollResponse))]
    [JsonSerializable(typeof(PlayerInfo))]
    internal sealed partial class AuthJsonContext : JsonSerializerContext
    {
    }
}
