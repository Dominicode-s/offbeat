using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Npgsql;
using Offbeat.Server.Auth;

namespace Offbeat.Server.Boards
{
    /// <summary>One player's best run on a board.</summary>
    public sealed record BoardEntry(long Rank, PlayerInfo Player, long RunId, double Accuracy, double KeyedAccuracy, double UnstableRate,
                                    double TapsPerSecond, double TopBpm, double TopSetUnstableRate, DateTimeOffset SubmittedAt);

    /// <summary>A page of a leaderboard, and where the viewer stands on it.</summary>
    /// <param name="DrillId">The ranked drill.</param>
    /// <param name="Title">Its title.</param>
    /// <param name="Scope">"global", "country", "bracket" or "friends".</param>
    /// <param name="Filter">The country code or rank-bracket digits the board is for, if any.</param>
    /// <param name="Page">From 1.</param>
    /// <param name="Total">Players on the board.</param>
    /// <param name="Entries">This page, best first.</param>
    /// <param name="Me">The viewer's own entry, wherever it is (null if they're not on the board or not signed in).</param>
    /// <param name="PageSize">Entries a page.</param>
    public sealed record Board(long DrillId, string Title, string Scope, string? Filter, int Page, int PageSize, long Total, IReadOnlyList<BoardEntry> Entries, BoardEntry? Me);

    /// <summary>
    /// Leaderboards for ranked drills (and ones no longer ranked, such as past weekly challenges: their boards stay readable): each player's best finished, unflagged run, ranked as the client ranks personal bests
    /// (DrillSummary.Compare): taps per second for speed tests; top BPM then that set's UR for ladders; keyed accuracy then
    /// UR for lenient alternate checks; accuracy then UR otherwise. An earlier run wins a tie.
    /// </summary>
    internal static class BoardEndpoints
    {
        public const int PAGE_SIZE = 50;

        public static void Map(IEndpointRouteBuilder app)
        {
            app.MapGet("/v1/leaderboards/{drillId:long}", board).RequireRateLimiting(RateLimits.READS);
            app.MapGet("/v1/friends", listFriends).RequireRateLimiting(RateLimits.READS);
            app.MapPut("/v1/friends/{playerId:long}", follow).RequireRateLimiting(RateLimits.READS);
            app.MapDelete("/v1/friends/{playerId:long}", unfollow).RequireRateLimiting(RateLimits.READS);
        }

        /// <summary>The ranking keys for a drill: fixed SQL from a whitelist, chosen by the drill's kind.</summary>
        internal static string OrderFor(JsonElement spec)
        {
            string kind = spec.TryGetProperty("kind", out var k) ? k.GetString() ?? string.Empty : string.Empty;
            bool lenient = kind == "alternate-check" && spec.TryGetProperty("strict", out var s) && s.ValueKind == JsonValueKind.False;

            return kind switch
            {
                "speed-test" => "taps_per_second DESC",
                "bpm-ladder" => "top_bpm DESC, top_set_ur ASC",
                _ when lenient => "keyed_accuracy DESC, unstable_rate ASC",
                _ => "accuracy DESC, unstable_rate ASC",
            } + ", submitted_at ASC, id ASC";
        }

        /// <summary>The osu! rank bracket a rank is in: its number of digits (1 for the top 9, 4 for 1,000–9,999…).</summary>
        internal static int BracketOf(int rank) => rank.ToString(System.Globalization.CultureInfo.InvariantCulture).Length;

        private static async Task<IResult> board(long drillId, string? scope, string? country, int? digits, int? page, HttpContext context,
                                                 NpgsqlDataSource database, CancellationToken cancellation)
        {
            scope = string.IsNullOrEmpty(scope) ? "global" : scope.ToLowerInvariant();
            int pageNumber = Math.Clamp(page ?? 1, 1, 10_000);
            var me = await Sessions.AuthenticateAsync(context, database, cancellation).ConfigureAwait(false);

            string title;
            JsonElement spec;
            await using (var command = database.CreateCommand("SELECT title, spec::text FROM drills WHERE id = $1"))
            {
                command.Parameters.Add(new NpgsqlParameter { Value = drillId });
                await using var reader = await command.ExecuteReaderAsync(cancellation).ConfigureAwait(false);
                if (!await reader.ReadAsync(cancellation).ConfigureAwait(false))
                    return Results.Problem("No such drill.", statusCode: StatusCodes.Status404NotFound);
                title = reader.GetString(0);
                using var json = JsonDocument.Parse(reader.GetString(1));
                spec = json.RootElement.Clone();
            }

            // Who's on this board.
            string filterSql;
            string? filter = null;
            object? filterValue = null;

            switch (scope)
            {
                case "global":
                    filterSql = "$3::text IS NULL";
                    break;

                case "country":
                    filter = (country ?? me?.Country)?.ToUpperInvariant();
                    if (filter is not { Length: 2 })
                        return Results.Problem("Which country? Sign in, or give ?country=XX.", statusCode: StatusCodes.Status400BadRequest);
                    filterSql = "u.country = $3::text";
                    filterValue = filter;
                    break;

                case "bracket":
                    int? bracket = digits ?? (me?.GlobalRank is int rank ? BracketOf(rank) : null);
                    if (bracket is not (>= 1 and <= 8))
                        return Results.Problem("Which bracket? Sign in with a ranked osu! account, or give ?digits=N.", statusCode: StatusCodes.Status400BadRequest);
                    filter = bracket.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    filterSql = "u.global_rank IS NOT NULL AND length(u.global_rank::text) = $3::integer";
                    filterValue = bracket.Value;
                    break;

                case "friends":
                    if (me == null)
                        return Results.Unauthorized();
                    filterSql = "$3::text IS NULL AND (r.user_id = $2 OR r.user_id IN (SELECT friend_id FROM friends WHERE user_id = $2))";
                    break;

                default:
                    return Results.Problem("Scope is global, country, bracket or friends.", statusCode: StatusCodes.Status400BadRequest);
            }

            string order = OrderFor(spec);

            // Each player's best run, then everyone ranked. The ORDER BY and filter are fixed strings from above, never input.
            string sql = $"""
                WITH eligible AS (
                    SELECT r.id, r.user_id, r.accuracy, r.keyed_accuracy, r.unstable_rate, r.top_set_ur, r.taps_per_second, r.top_bpm, r.submitted_at
                    FROM runs r JOIN users u ON u.id = r.user_id
                    WHERE r.drill_id = $1 AND r.status = 'ok' AND r.completed AND NOT u.banned AND {filterSql}
                ),
                best AS (
                    SELECT DISTINCT ON (user_id) * FROM eligible ORDER BY user_id, {order}
                ),
                ranked AS (
                    SELECT best.*, row_number() OVER (ORDER BY {order}) AS rank FROM best
                ),
                total AS (SELECT count(*) AS n FROM best)
                SELECT ranked.rank, (SELECT n FROM total), u.id, u.osu_id, u.username, u.country, u.global_rank, ranked.id, ranked.accuracy,
                       ranked.keyed_accuracy, ranked.unstable_rate, ranked.taps_per_second, ranked.top_bpm, ranked.top_set_ur, ranked.submitted_at
                FROM ranked JOIN users u ON u.id = ranked.user_id
                WHERE ranked.rank > $4 AND ranked.rank <= $5 OR ranked.user_id = $2
                ORDER BY ranked.rank
                """;

            var entries = new List<BoardEntry>();
            BoardEntry? mine = null;
            long total = 0;

            await using (var command = database.CreateCommand(sql))
            {
                command.Parameters.Add(new NpgsqlParameter { Value = drillId });
                command.Parameters.Add(new NpgsqlParameter { Value = me?.Id ?? -1L });
                command.Parameters.Add(filterValue is int number
                    ? new NpgsqlParameter { Value = number, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Integer }
                    : new NpgsqlParameter { Value = filterValue ?? DBNull.Value, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Text });
                command.Parameters.Add(new NpgsqlParameter { Value = (long)(pageNumber - 1) * PAGE_SIZE });
                command.Parameters.Add(new NpgsqlParameter { Value = (long)pageNumber * PAGE_SIZE });

                await using var r = await command.ExecuteReaderAsync(cancellation).ConfigureAwait(false);
                while (await r.ReadAsync(cancellation).ConfigureAwait(false))
                {
                    total = r.GetInt64(1);
                    var entry = new BoardEntry(
                        r.GetInt64(0),
                        new PlayerInfo(r.GetInt64(2), r.GetInt64(3), r.GetString(4), r.IsDBNull(5) ? null : r.GetString(5), r.IsDBNull(6) ? null : r.GetInt32(6)),
                        r.GetInt64(7), r.GetDouble(8), r.GetDouble(9), r.GetDouble(10), r.GetDouble(11), r.GetDouble(12), r.GetDouble(13),
                        r.GetFieldValue<DateTimeOffset>(14));

                    if (entry.Player.Id == me?.Id)
                        mine = entry;
                    if (entry.Rank > (long)(pageNumber - 1) * PAGE_SIZE && entry.Rank <= (long)pageNumber * PAGE_SIZE)
                        entries.Add(entry);
                }
            }

            // A page past the end has no rows to read the total from: count it on its own.
            if (entries.Count == 0 && mine == null)
                total = await countAsync(database, sql, drillId, me?.Id ?? -1L, filterValue, cancellation).ConfigureAwait(false);

            return Results.Ok(new Board(drillId, title, scope, filter, pageNumber, PAGE_SIZE, total, entries, mine));
        }

        /// <summary>Players on the board, for a page with no rows: the same query, counted.</summary>
        private static async Task<long> countAsync(NpgsqlDataSource database, string boardSql, long drillId, long me, object? filterValue, CancellationToken cancellation)
        {
            // Everything up to the final SELECT is the same set of CTEs.
            string ctes = boardSql[..boardSql.IndexOf("SELECT ranked.rank", StringComparison.Ordinal)];
            await using var command = database.CreateCommand(ctes + "SELECT n FROM total WHERE $4::bigint IS NOT NULL AND $5::bigint IS NOT NULL");
            command.Parameters.Add(new NpgsqlParameter { Value = drillId });
            command.Parameters.Add(new NpgsqlParameter { Value = me });
            command.Parameters.Add(filterValue is int number
                ? new NpgsqlParameter { Value = number, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Integer }
                : new NpgsqlParameter { Value = filterValue ?? DBNull.Value, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Text });
            command.Parameters.Add(new NpgsqlParameter { Value = 0L });
            command.Parameters.Add(new NpgsqlParameter { Value = 0L });
            return (long)(await command.ExecuteScalarAsync(cancellation).ConfigureAwait(false) ?? 0L);
        }

        private static async Task<IResult> listFriends(HttpContext context, NpgsqlDataSource database, CancellationToken cancellation)
        {
            if (await Sessions.AuthenticateAsync(context, database, cancellation).ConfigureAwait(false) is not PlayerInfo me)
                return Results.Unauthorized();

            var friends = new List<PlayerInfo>();
            await using var command = database.CreateCommand("""
                SELECT u.id, u.osu_id, u.username, u.country, u.global_rank
                FROM friends f JOIN users u ON u.id = f.friend_id WHERE f.user_id = $1 AND NOT u.banned ORDER BY lower(u.username)
                """);
            command.Parameters.Add(new NpgsqlParameter { Value = me.Id });
            await using var reader = await command.ExecuteReaderAsync(cancellation).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellation).ConfigureAwait(false))
                friends.Add(AuthEndpoints.ReadPlayer(reader));

            return Results.Ok(friends);
        }

        private static async Task<IResult> follow(long playerId, HttpContext context, NpgsqlDataSource database, CancellationToken cancellation)
        {
            if (await Sessions.AuthenticateAsync(context, database, cancellation).ConfigureAwait(false) is not PlayerInfo me)
                return Results.Unauthorized();
            if (playerId == me.Id)
                return Results.Problem("You can't follow yourself.", statusCode: StatusCodes.Status400BadRequest);

            await using var command = database.CreateCommand("""
                INSERT INTO friends (user_id, friend_id) SELECT $1, id FROM users WHERE id = $2
                ON CONFLICT DO NOTHING
                RETURNING friend_id
                """);
            command.Parameters.Add(new NpgsqlParameter { Value = me.Id });
            command.Parameters.Add(new NpgsqlParameter { Value = playerId });
            object? added = await command.ExecuteScalarAsync(cancellation).ConfigureAwait(false);

            // Already following is fine; an unknown player isn't.
            if (added == null && !await exists(database, playerId, cancellation).ConfigureAwait(false))
                return Results.Problem("No such player.", statusCode: StatusCodes.Status404NotFound);
            return Results.NoContent();
        }

        private static async Task<IResult> unfollow(long playerId, HttpContext context, NpgsqlDataSource database, CancellationToken cancellation)
        {
            if (await Sessions.AuthenticateAsync(context, database, cancellation).ConfigureAwait(false) is not PlayerInfo me)
                return Results.Unauthorized();

            await using var command = database.CreateCommand("DELETE FROM friends WHERE user_id = $1 AND friend_id = $2");
            command.Parameters.Add(new NpgsqlParameter { Value = me.Id });
            command.Parameters.Add(new NpgsqlParameter { Value = playerId });
            await command.ExecuteNonQueryAsync(cancellation).ConfigureAwait(false);
            return Results.NoContent();
        }

        private static async Task<bool> exists(NpgsqlDataSource database, long playerId, CancellationToken cancellation)
        {
            await using var command = database.CreateCommand("SELECT 1 FROM users WHERE id = $1");
            command.Parameters.Add(new NpgsqlParameter { Value = playerId });
            return await command.ExecuteScalarAsync(cancellation).ConfigureAwait(false) != null;
        }
    }

    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
    [JsonSerializable(typeof(Board))]
    [JsonSerializable(typeof(List<PlayerInfo>))]
    internal sealed partial class BoardJsonContext : JsonSerializerContext
    {
    }
}
