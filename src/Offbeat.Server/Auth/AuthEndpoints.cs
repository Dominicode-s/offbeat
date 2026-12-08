using System;
using System.Net;
using System.Net.Http;
using System.Text.Json;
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

    /// <summary>Starting a sign-in: the loopback port the client is listening on, and a tag it'll know the return by.</summary>
    public sealed record StartRequest(int Port, string ReturnTag);

    public sealed record StartResponse(string LoginId, string AuthorizeUrl, int ExpiresInSeconds);

    /// <summary>Finishing one: the login ID from start, and the code the browser brought to the client's loopback port.</summary>
    public sealed record CompleteRequest(string LoginId, string Code);

    public sealed record CompleteResponse(string SessionToken, PlayerInfo Player);

    /// <summary>
    /// osu! sign-in for a desktop app, with one registered callback and nothing secret in the client:
    /// <list type="number">
    /// <item>the client listens on a loopback port and starts a sign-in, getting a secret login ID and osu!'s authorize URL;</item>
    /// <item>osu! sends the player back to this server, which swaps the code for a token (with the client secret, which never
    /// leaves the server), reads who they are, revokes osu!'s token, and redirects the browser to the client's loopback port
    /// with a one-time completion code;</item>
    /// <item>the client, holding both the login ID and the code, completes and gets a session token.</item>
    /// </list>
    /// Someone who starts a sign-in and gets another player to follow the link gets nothing: the redirect, and its code, land
    /// on that player's own machine.
    /// </summary>
    internal static partial class AuthEndpoints
    {
        public static readonly TimeSpan LOGIN_LIFETIME = TimeSpan.FromMinutes(10);
        public static readonly TimeSpan SESSION_LIFETIME = TimeSpan.FromDays(180);

        /// <summary>The path the client's loopback listener answers.</summary>
        public const string LOOPBACK_PATH = "/offbeat-sign-in";

        public static void Map(IEndpointRouteBuilder app)
        {
            app.MapPost("/v1/auth/start", start).RequireRateLimiting(RateLimits.AUTH_START);
            app.MapGet("/v1/auth/callback", callback).RequireRateLimiting(RateLimits.AUTH_START);
            app.MapPost("/v1/auth/complete", complete).RequireRateLimiting(RateLimits.AUTH_POLL);
            app.MapGet("/v1/me", me);
            app.MapPost("/v1/auth/logout", logout);
        }

        private static async Task<IResult> start(StartRequest request, NpgsqlDataSource database, IOptions<ServerOptions> options, CancellationToken cancellation)
        {
            if (!options.Value.SignInConfigured)
                return Results.Problem("Sign-in isn't set up on this server.", statusCode: StatusCodes.Status503ServiceUnavailable);
            if (request.Port is < 1024 or > 65535)
                return Results.Problem("Not a usable port.", statusCode: StatusCodes.Status400BadRequest);
            if (string.IsNullOrEmpty(request.ReturnTag) || request.ReturnTag.Length > 64)
                return Results.Problem("Not a usable return tag.", statusCode: StatusCodes.Status400BadRequest);

            string loginId = Secrets.New();
            string state = Secrets.New();

            // Tidy up as we go. (One statement per command: Npgsql's positional parameters don't allow several.)
            await execute(database, "DELETE FROM login_attempts WHERE expires_at < now()", cancellation).ConfigureAwait(false);
            await execute(database, "DELETE FROM sessions WHERE expires_at < now()", cancellation).ConfigureAwait(false);

            await using (var command = database.CreateCommand(
                             "INSERT INTO login_attempts (id_hash, state, port, return_tag, expires_at) VALUES ($1, $2, $3, $4, now() + $5)"))
            {
                command.Parameters.Add(new NpgsqlParameter { Value = Secrets.Hash(loginId) });
                command.Parameters.Add(new NpgsqlParameter { Value = state });
                command.Parameters.Add(new NpgsqlParameter { Value = request.Port });
                command.Parameters.Add(new NpgsqlParameter { Value = request.ReturnTag });
                command.Parameters.Add(new NpgsqlParameter { Value = LOGIN_LIFETIME });
                await command.ExecuteNonQueryAsync(cancellation).ConfigureAwait(false);
            }

            return Results.Ok(new StartResponse(loginId, OsuApi.AuthorizeUrl(options.Value, state), (int)LOGIN_LIFETIME.TotalSeconds));
        }

        /// <summary>Where osu! sends the player back. Ends by sending the browser on to the client's loopback port.</summary>
        private static async Task<IResult> callback(string? code, string? state, string? error, NpgsqlDataSource database, IOsuApi osu,
                                                    ILogger<Program> logger)
        {
            // Nothing here stops half-way because the browser went away: the attempt must end up settled either way.
            var done = CancellationToken.None;

            if (string.IsNullOrEmpty(state) || state.Length > 100)
                return page(HttpStatusCode.BadRequest, "That sign-in link isn't complete. Start again from Offbeat.");

            // Claim the attempt before anything else, so a repeated or late callback can't race this one.
            Loopback? found = null;
            await using (var claim = database.CreateCommand(
                             "UPDATE login_attempts SET claimed = true WHERE state = $1 AND NOT claimed AND expires_at > now() RETURNING port, return_tag"))
            {
                claim.Parameters.Add(new NpgsqlParameter { Value = state });
                await using var reader = await claim.ExecuteReaderAsync(done).ConfigureAwait(false);
                if (await reader.ReadAsync(done).ConfigureAwait(false))
                    found = new Loopback(reader.GetInt32(0), reader.GetString(1));
            }

            if (found is not Loopback loopback)
                return page(HttpStatusCode.BadRequest, "That sign-in has expired or was already used. Start again from Offbeat.");

            if (!string.IsNullOrEmpty(error) || string.IsNullOrEmpty(code))
                return BackToClient(loopback, error: error == "access_denied" ? "cancelled" : "denied");

            OsuUser user;
            try
            {
                string token = await osu.ExchangeCodeAsync(code, done).ConfigureAwait(false);
                try
                {
                    user = await osu.GetMeAsync(token, done).ConfigureAwait(false);
                }
                finally
                {
                    await revokeQuietly(osu, token, logger).ConfigureAwait(false);
                }
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException)
            {
                logSignInFailed(logger, e);
                return BackToClient(loopback, error: "osu-unreachable");
            }

            string completion = Secrets.New();
            bool banned;

            await using (var upsert = database.CreateCommand("""
                INSERT INTO users (osu_id, username, country, global_rank) VALUES ($1, $2, $3, $4)
                ON CONFLICT (osu_id) DO UPDATE SET username = excluded.username, country = excluded.country,
                                                   global_rank = excluded.global_rank, last_seen = now()
                RETURNING id, banned
                """))
            {
                upsert.Parameters.Add(new NpgsqlParameter { Value = user.Id });
                upsert.Parameters.Add(new NpgsqlParameter { Value = user.Username });
                upsert.Parameters.Add(new NpgsqlParameter { Value = (object?)user.CountryCode ?? DBNull.Value });
                upsert.Parameters.Add(new NpgsqlParameter { Value = (object?)user.GlobalRank ?? DBNull.Value });
                await using var reader = await upsert.ExecuteReaderAsync(done).ConfigureAwait(false);
                await reader.ReadAsync(done).ConfigureAwait(false);
                long id = reader.GetInt64(0);
                banned = reader.GetBoolean(1);
                await reader.DisposeAsync().ConfigureAwait(false);

                if (banned)
                    return BackToClient(loopback, error: "banned");

                await using var bind = database.CreateCommand(
                    "UPDATE login_attempts SET user_id = $1, completion_hash = $2 WHERE state = $3 AND claimed AND user_id IS NULL AND expires_at > now()");
                bind.Parameters.Add(new NpgsqlParameter { Value = id });
                bind.Parameters.Add(new NpgsqlParameter { Value = Secrets.Hash(completion) });
                bind.Parameters.Add(new NpgsqlParameter { Value = state });

                if (await bind.ExecuteNonQueryAsync(done).ConfigureAwait(false) == 0)
                    return BackToClient(loopback, error: "expired");
            }

            return BackToClient(loopback, code: completion);
        }

        /// <summary>The client's last step: with the login ID and the code its loopback port received, a session token, once.</summary>
        private static async Task<IResult> complete(CompleteRequest request, NpgsqlDataSource database, CancellationToken cancellation)
        {
            if (string.IsNullOrEmpty(request.LoginId) || request.LoginId.Length > 100 || string.IsNullOrEmpty(request.Code) || request.Code.Length > 100)
                return Results.BadRequest();

            await using var connection = await database.OpenConnectionAsync(cancellation).ConfigureAwait(false);
            await using var transaction = await connection.BeginTransactionAsync(cancellation).ConfigureAwait(false);

            long? userId = null;
            await using (var take = new NpgsqlCommand("""
                DELETE FROM login_attempts
                WHERE id_hash = $1 AND completion_hash = $2 AND user_id IS NOT NULL AND expires_at > now()
                RETURNING user_id
                """, connection, transaction))
            {
                take.Parameters.Add(new NpgsqlParameter { Value = Secrets.Hash(request.LoginId) });
                take.Parameters.Add(new NpgsqlParameter { Value = Secrets.Hash(request.Code) });
                if (await take.ExecuteScalarAsync(cancellation).ConfigureAwait(false) is long id)
                    userId = id;
            }

            if (userId == null)
                return Results.Problem("That sign-in isn't valid (or has expired). Start again.", statusCode: StatusCodes.Status400BadRequest);

            string session = Secrets.New();
            await using (var create = new NpgsqlCommand("INSERT INTO sessions (token_hash, user_id, expires_at) VALUES ($1, $2, now() + $3)", connection, transaction))
            {
                create.Parameters.Add(new NpgsqlParameter { Value = Secrets.Hash(session) });
                create.Parameters.Add(new NpgsqlParameter { Value = userId.Value });
                create.Parameters.Add(new NpgsqlParameter { Value = SESSION_LIFETIME });
                await create.ExecuteNonQueryAsync(cancellation).ConfigureAwait(false);
            }

            PlayerInfo player;
            await using (var read = new NpgsqlCommand("SELECT id, osu_id, username, country, global_rank FROM users WHERE id = $1", connection, transaction))
            {
                read.Parameters.Add(new NpgsqlParameter { Value = userId.Value });
                await using var reader = await read.ExecuteReaderAsync(cancellation).ConfigureAwait(false);
                await reader.ReadAsync(cancellation).ConfigureAwait(false);
                player = ReadPlayer(reader);
            }

            await transaction.CommitAsync(cancellation).ConfigureAwait(false);
            return Results.Ok(new CompleteResponse(session, player));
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

        /// <summary>The client's loopback listener: its port, and the tag it'll know this return by.</summary>
        internal readonly record struct Loopback(int Port, string Tag);

        /// <summary>Sends the browser to the client's loopback listener, with the completion code or what went wrong.</summary>
        internal static IResult BackToClient(Loopback loopback, string? code = null, string? error = null)
        {
            string query = code != null ? "code=" + Uri.EscapeDataString(code) : "error=" + Uri.EscapeDataString(error ?? "unknown");
            return Results.Redirect($"http://127.0.0.1:{loopback.Port}{LOOPBACK_PATH}?tag={Uri.EscapeDataString(loopback.Tag)}&{query}");
        }

        private static async Task execute(NpgsqlDataSource database, string sql, CancellationToken cancellation)
        {
            await using var command = database.CreateCommand(sql);
            await command.ExecuteNonQueryAsync(cancellation).ConfigureAwait(false);
        }

        private static async Task revokeQuietly(IOsuApi osu, string token, ILogger logger)
        {
            try
            {
                await osu.RevokeAsync(token, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
            {
                // It expires by itself within a day; not worth failing the sign-in over.
                logRevokeFailed(logger, e);
            }
        }

        /// <summary>A plain page for the browser, for when there's no client to send it back to. The message is ours.</summary>
        private static IResult page(HttpStatusCode status, string message) => Results.Content(
            "<!doctype html><meta charset=utf-8><title>Offbeat</title>"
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
    [JsonSerializable(typeof(StartRequest))]
    [JsonSerializable(typeof(StartResponse))]
    [JsonSerializable(typeof(CompleteRequest))]
    [JsonSerializable(typeof(CompleteResponse))]
    [JsonSerializable(typeof(PlayerInfo))]
    internal sealed partial class AuthJsonContext : JsonSerializerContext
    {
    }
}
