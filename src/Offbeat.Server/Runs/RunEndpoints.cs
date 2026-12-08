using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Options;
using Npgsql;
using NpgsqlTypes;
using Offbeat.Core.Drills;
using Offbeat.Server.Auth;

namespace Offbeat.Server.Runs
{
    /// <summary>A drill with a leaderboard.</summary>
    /// <param name="Id">Its ID, which submissions name.</param>
    /// <param name="Title">What to call it.</param>
    /// <param name="Spec">The drill, as JSON (seed included: everyone plays the same notes).</param>
    /// <param name="OverallDifficulty">The OD it's judged at.</param>
    public sealed record RankedDrill(long Id, string Title, JsonElement Spec, double OverallDifficulty);

    /// <summary>A run to submit: its raw record only. Scores are worked out here, never taken from the client.</summary>
    /// <param name="DrillId">Which ranked drill.</param>
    /// <param name="OverallDifficulty">The OD it was played at (must be the drill's).</param>
    /// <param name="Completed">Whether it was finished.</param>
    /// <param name="ClientVersion">The client's version.</param>
    /// <param name="Log">The tap log (<see cref="DrillLog"/>), base64.</param>
    public sealed record RunSubmission(long DrillId, double OverallDifficulty, bool Completed, string ClientVersion, string Log);

    /// <summary>What the server made of a run.</summary>
    /// <param name="RunId">Its ID.</param>
    /// <param name="Status">"ok", or "flagged" (kept, but off the leaderboards until someone looks).</param>
    /// <param name="Flags">Why it was flagged.</param>
    /// <param name="Accuracy">As re-scored here.</param>
    /// <param name="UnstableRate">As re-scored here.</param>
    /// <param name="TapsPerSecond">As re-scored here (speed tests).</param>
    /// <param name="TopBpm">As re-scored here (ladders).</param>
    public sealed record RunResult(long RunId, string Status, IReadOnlyList<string> Flags, double Accuracy, double UnstableRate, double TapsPerSecond, double TopBpm);

    /// <summary>
    /// Ranked drills and run submissions. A run is the raw tap log: the drill is regenerated from its spec and the log
    /// re-scored with the same code the client uses, so a client can't claim a score; implausible runs are flagged, never
    /// silently dropped.
    /// </summary>
    internal static class RunEndpoints
    {
        /// <summary>Largest log accepted: far more than any drill's (a 15-set ladder of 512 notes, overtapped, is under 200 KB).</summary>
        public const int MAX_LOG_BYTES = 1024 * 1024;

        public static void Map(IEndpointRouteBuilder app)
        {
            app.MapGet("/v1/drills/ranked", ranked).RequireRateLimiting(RateLimits.READS);
            app.MapGet("/v1/runs/{runId:long}/log", log).RequireRateLimiting(RateLimits.LOGS);
            app.MapPost("/v1/runs", submit).RequireRateLimiting(RateLimits.RUNS).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(2 * MAX_LOG_BYTES));
        }

        /// <summary>
        /// Drills that take runs: the standing ranked drills, and the challenge whose week is running (made if need be). A past
        /// week's challenge no longer does.
        /// </summary>
        internal const string TAKES_RUNS = """
            ranked AND (id NOT IN (SELECT drill_id FROM challenges)
                        OR id IN (SELECT drill_id FROM challenges WHERE starts_at <= now() AND now() < ends_at))
            """;

        private static async Task<IResult> ranked(NpgsqlDataSource database, CancellationToken cancellation)
        {
            await Challenges.Weekly.EnsureCurrentAsync(database, null, cancellation).ConfigureAwait(false);

            var drills = new List<RankedDrill>();
            await using var command = database.CreateCommand($"SELECT id, title, spec::text, od FROM drills WHERE {TAKES_RUNS} ORDER BY id");
            await using var reader = await command.ExecuteReaderAsync(cancellation).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellation).ConfigureAwait(false))
            {
                using var spec = JsonDocument.Parse(reader.GetString(2));
                drills.Add(new RankedDrill(reader.GetInt64(0), reader.GetString(1), spec.RootElement.Clone(), reader.GetDouble(3)));
            }

            return Results.Ok(drills);
        }

        /// <summary>
        /// A run that's on a leaderboard (its player's best there, finished, shown, the player not banned): its taps, to
        /// race. It's marked as handed out, and later submissions are checked against it for copies (see <see cref="copiedFrom"/>).
        /// </summary>
        private static async Task<IResult> log(long runId, NpgsqlDataSource database, CancellationToken cancellation)
        {
            long drillId;
            string order;
            await using (var drill = database.CreateCommand("SELECT r.drill_id, d.spec::text FROM runs r JOIN drills d ON d.id = r.drill_id WHERE r.id = $1"))
            {
                drill.Parameters.Add(new NpgsqlParameter { Value = runId });
                await using var reader = await drill.ExecuteReaderAsync(cancellation).ConfigureAwait(false);
                if (!await reader.ReadAsync(cancellation).ConfigureAwait(false))
                    return Results.Problem("That run isn't on a leaderboard.", statusCode: StatusCodes.Status404NotFound);
                drillId = reader.GetInt64(0);
                using var spec = JsonDocument.Parse(reader.GetString(1));
                order = Boards.BoardEndpoints.OrderFor(spec.RootElement);
            }

            // The board's own rule for each player's best (the ORDER BY is fixed SQL from a whitelist, never input).
            await using var command = database.CreateCommand($"""
                WITH eligible AS (
                    SELECT r.* FROM runs r JOIN users u ON u.id = r.user_id
                    WHERE r.drill_id = $2 AND r.status = 'ok' AND r.completed AND NOT u.banned
                ),
                best AS (
                    SELECT DISTINCT ON (user_id) id FROM eligible ORDER BY user_id, {order}
                )
                UPDATE runs r SET log_served = true FROM users u
                WHERE r.id = $1 AND r.id IN (SELECT id FROM best) AND u.id = r.user_id
                RETURNING r.drill_id, u.username, r.od, r.completed, r.log
                """);
            command.Parameters.Add(new NpgsqlParameter { Value = runId });
            command.Parameters.Add(new NpgsqlParameter { Value = drillId });
            await using var row = await command.ExecuteReaderAsync(cancellation).ConfigureAwait(false);
            if (!await row.ReadAsync(cancellation).ConfigureAwait(false))
                return Results.Problem("That run isn't on a leaderboard.", statusCode: StatusCodes.Status404NotFound);

            return Results.Ok(new RunLog(runId, row.GetInt64(0), row.GetString(1), row.GetDouble(2), row.GetBoolean(3),
                Convert.ToBase64String(row.GetFieldValue<byte[]>(4))));
        }

        /// <summary>Handed-out logs compared with each new run: the top of the board, where a copy would be worth making.</summary>
        public const int COPY_CHECK_RUNS = 50;

        /// <summary>
        /// Whether <paramref name="run"/> looks copied from another player's handed-out log (its timing following that log's
        /// too closely, even with noise added or every tap moved).
        /// </summary>
        private static async Task<bool> copiedFrom(DrillRun run, long drillId, long playerId, NpgsqlConnection connection, NpgsqlTransaction transaction,
                                                   CancellationToken cancellation)
        {
            using var specJson = JsonDocument.Parse(DrillJson.Serialize(run.Spec));
            string order = Boards.BoardEndpoints.OrderFor(specJson.RootElement);

            await using var command = new NpgsqlCommand($"""
                SELECT r.od, r.completed, r.log FROM runs r
                WHERE r.drill_id = $1 AND r.user_id <> $2 AND r.log_served AND r.status = 'ok' AND r.completed
                ORDER BY {order} LIMIT {COPY_CHECK_RUNS}
                """, connection, transaction);
            command.Parameters.Add(new NpgsqlParameter { Value = drillId });
            command.Parameters.Add(new NpgsqlParameter { Value = playerId });
            await using var reader = await command.ExecuteReaderAsync(cancellation).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellation).ConfigureAwait(false))
            {
                DrillRun other;
                try
                {
                    other = DrillLog.Rescore(run.Spec, reader.GetDouble(0), DrillLog.Read(reader.GetFieldValue<byte[]>(2)), reader.GetBoolean(1));
                }
                catch (FormatException)
                {
                    continue;
                }

                if (Plausibility.Resemblance(run, other) > Plausibility.MAX_RESEMBLANCE)
                    return true;
            }

            return false;
        }

        private static async Task<IResult> submit(RunSubmission submission, HttpContext context, NpgsqlDataSource database, IOptions<ServerOptions> options,
                                                  CancellationToken cancellation)
        {
            var player = await Sessions.AuthenticateAsync(context, database, cancellation).ConfigureAwait(false);
            if (player == null)
                return Results.Unauthorized();

            await using (var recent = database.CreateCommand("SELECT count(*) FROM runs WHERE user_id = $1 AND submitted_at > now() - interval '1 hour'"))
            {
                recent.Parameters.Add(new NpgsqlParameter { Value = player.Id });
                if ((long)(await recent.ExecuteScalarAsync(cancellation).ConfigureAwait(false))! >= RateLimits.RUNS_PER_PLAYER_PER_HOUR)
                    return Results.Problem("Too many runs this hour. Try again later.", statusCode: StatusCodes.Status429TooManyRequests);
            }

            if (!ClientVersion.IsAtLeast(submission.ClientVersion, options.Value.MinimumClientVersion))
            {
                return Results.Problem($"This version of Offbeat is too old to submit runs: update to {options.Value.MinimumClientVersion} or later.",
                    statusCode: StatusCodes.Status426UpgradeRequired);
            }

            byte[] log;
            try
            {
                log = Convert.FromBase64String(submission.Log ?? string.Empty);
            }
            catch (FormatException)
            {
                return Results.Problem("The run's log isn't valid.", statusCode: StatusCodes.Status400BadRequest);
            }

            if (log.Length > MAX_LOG_BYTES)
                return Results.Problem("The run's log is too large.", statusCode: StatusCodes.Status413PayloadTooLarge);

            // The drill as the server knows it: the client doesn't get to say what was played.
            DrillSpec spec;
            double od;
            await using (var command = database.CreateCommand($"SELECT spec::text, od FROM drills WHERE id = $1 AND {TAKES_RUNS}"))
            {
                command.Parameters.Add(new NpgsqlParameter { Value = submission.DrillId });
                await using var reader = await command.ExecuteReaderAsync(cancellation).ConfigureAwait(false);
                if (!await reader.ReadAsync(cancellation).ConfigureAwait(false))
                    return Results.Problem("No such ranked drill.", statusCode: StatusCodes.Status404NotFound);

                spec = DrillJson.Deserialize(reader.GetString(0));
                od = reader.GetDouble(1);
            }

            if (submission.OverallDifficulty != od)
                return Results.Problem($"This drill is ranked at OD {od}.", statusCode: StatusCodes.Status400BadRequest);

            DrillRun run;
            try
            {
                run = DrillLog.Rescore(spec, od, DrillLog.Read(log), submission.Completed);
            }
            catch (FormatException e)
            {
                // Not a log this drill could have produced (bad format, impossible sets, taps out of order…).
                return Results.Problem($"The run couldn't be checked: {e.Message}", statusCode: StatusCodes.Status400BadRequest);
            }

            if (run.Sets.Sum(s => s.Judge.Taps.Count) == 0)
                return Results.Problem("Nothing was played.", statusCode: StatusCodes.Status400BadRequest);

            var summary = DrillSummary.Of(run);
            var flags = new List<string>(Plausibility.Check(run));
            byte[] hash = SHA256.HashData(log);

            await using var connection = await database.OpenConnectionAsync(cancellation).ConfigureAwait(false);
            await using var transaction = await connection.BeginTransactionAsync(cancellation).ConfigureAwait(false);

            // The same run twice from one player is one run; another player's copy of it (on the same drill) is a replay.
            await using (var duplicates = new NpgsqlCommand("SELECT id, user_id FROM runs WHERE log_sha256 = $1 AND drill_id = $2", connection, transaction))
            {
                duplicates.Parameters.Add(new NpgsqlParameter { Value = hash });
                duplicates.Parameters.Add(new NpgsqlParameter { Value = submission.DrillId });
                await using var reader = await duplicates.ExecuteReaderAsync(cancellation).ConfigureAwait(false);
                while (await reader.ReadAsync(cancellation).ConfigureAwait(false))
                {
                    if (reader.GetInt64(1) == player.Id)
                        return Results.Conflict(new DuplicateRun(reader.GetInt64(0), "This run was already submitted."));

                    if (!flags.Contains("replay"))
                        flags.Add("replay");
                }
            }

            if (!flags.Contains("replay") && await copiedFrom(run, submission.DrillId, player.Id, connection, transaction, cancellation).ConfigureAwait(false))
                flags.Add("copied");

            string status = flags.Count > 0 ? "flagged" : "ok";
            long runId;

            await using (var insert = new NpgsqlCommand("""
                INSERT INTO runs (user_id, drill_id, od, log, client_version, completed, accuracy, keyed_accuracy, unstable_rate, top_set_ur,
                                  mean_error_ms, max_combo, wrong_keys, taps_per_second, top_bpm, status, flags, log_sha256)
                VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13, $14, $15, $16, $17, $18)
                RETURNING id
                """, connection, transaction))
            {
                object[] values =
                {
                    player.Id, submission.DrillId, od, log, truncate(submission.ClientVersion, 64), submission.Completed, summary.Accuracy,
                    summary.KeyedAccuracy, summary.UnstableRate, summary.TopSetUnstableRate, summary.MeanErrorMs, summary.MaxCombo, summary.WrongKeys,
                    summary.TapsPerSecond, summary.TopBpm, status,
                };
                foreach (object v in values)
                    insert.Parameters.Add(new NpgsqlParameter { Value = v });
                insert.Parameters.Add(new NpgsqlParameter { Value = flags.ToArray(), NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Text });
                insert.Parameters.Add(new NpgsqlParameter { Value = hash });
                try
                {
                    runId = (long)(await insert.ExecuteScalarAsync(cancellation).ConfigureAwait(false))!;
                }
                catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation)
                {
                    // The same run sent twice at once: the other request stored it.
                    return Results.Conflict(new DuplicateRun(0, "This run was already submitted."));
                }
            }

            if (flags.Count > 0)
            {
                await using var audit = new NpgsqlCommand(
                    "INSERT INTO audit_log (actor, action, target, detail) VALUES ('server', 'run-flagged', $1, $2::jsonb)", connection, transaction);
                audit.Parameters.Add(new NpgsqlParameter { Value = $"run:{runId}" });
                audit.Parameters.Add(new NpgsqlParameter { Value = JsonSerializer.Serialize(flags, RunJsonContext.Default.ListString) });
                await audit.ExecuteNonQueryAsync(cancellation).ConfigureAwait(false);
            }

            await transaction.CommitAsync(cancellation).ConfigureAwait(false);

            return Results.Created($"/v1/runs/{runId}",
                new RunResult(runId, status, flags, summary.Accuracy, summary.UnstableRate, summary.TapsPerSecond, summary.TopBpm));
        }

        private static string truncate(string? value, int length) => string.IsNullOrEmpty(value) ? "unknown" : value.Length <= length ? value : value[..length];
    }

    /// <summary>The run was already submitted, as this one.</summary>
    public sealed record DuplicateRun(long RunId, string Detail);

    /// <summary>A leaderboard run's tap log, for racing it as a ghost.</summary>
    public sealed record RunLog(long RunId, long DrillId, string Player, double OverallDifficulty, bool Completed, string Log);

    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
    [JsonSerializable(typeof(DuplicateRun))]
    [JsonSerializable(typeof(List<RankedDrill>))]
    [JsonSerializable(typeof(RunSubmission))]
    [JsonSerializable(typeof(RunResult))]
    [JsonSerializable(typeof(RunLog))]
    [JsonSerializable(typeof(List<string>))]
    internal sealed partial class RunJsonContext : JsonSerializerContext
    {
    }
}
