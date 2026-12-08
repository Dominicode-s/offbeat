using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Npgsql;
using Offbeat.Core.Drills;

namespace Offbeat.Server.Admin
{
    /// <summary>
    /// Moderation from the server's own command line, so there's no admin login to attack:
    /// <c>docker compose exec server dotnet Offbeat.Server.dll admin &lt;command&gt;</c>. Every change is written to the audit log.
    /// </summary>
    internal static class AdminCli
    {
        public const string USAGE = """
            Offbeat server admin. Commands:
              flagged [limit]              Runs waiting for review, oldest first.
              run <run id>                 One run in full.
              approve <run id> [note]      Show a flagged run on the leaderboards.
              hide <run id> [note]         Take a run off the leaderboards (it's kept).
              ban <player id> [note]       Hide a player and stop them signing in or submitting.
              unban <player id> [note]
              drills                       Ranked drills.
              rank <spec.json> <od> <title...>   Make a ranked drill from a spec file.
              unrank <drill id> [note]     Stop a drill taking runs (its board stays readable).
              hide-plan <code> [note]      Stop a published plan being fetched.
              audit [limit]                The audit log, newest first.
            """;

        /// <returns>The exit code: 0 done, 1 refused or not found, 2 bad usage.</returns>
        public static async Task<int> RunAsync(string[] args, NpgsqlDataSource database, TextWriter output, string actor, CancellationToken cancellation = default)
        {
            if (args.Length == 0)
            {
                await output.WriteLineAsync(USAGE).ConfigureAwait(false);
                return 2;
            }

            string note = args.Length > 2 ? string.Join(' ', args[2..]) : string.Empty;

            try
            {
                switch (args[0])
                {
                    case "flagged":
                        return await flagged(database, output, args.Length > 1 ? int.Parse(args[1], CultureInfo.InvariantCulture) : 50, cancellation).ConfigureAwait(false);

                    case "run" when args.Length > 1:
                        return await run(database, output, id(args[1]), cancellation).ConfigureAwait(false);

                    case "approve" when args.Length > 1:
                        return await setStatus(database, output, actor, id(args[1]), "ok", "run-approved", note, cancellation).ConfigureAwait(false);

                    case "hide" when args.Length > 1:
                        return await setStatus(database, output, actor, id(args[1]), "hidden", "run-hidden", note, cancellation).ConfigureAwait(false);

                    case "ban" when args.Length > 1:
                        return await setBanned(database, output, actor, id(args[1]), true, note, cancellation).ConfigureAwait(false);

                    case "unban" when args.Length > 1:
                        return await setBanned(database, output, actor, id(args[1]), false, note, cancellation).ConfigureAwait(false);

                    case "drills":
                        return await drills(database, output, cancellation).ConfigureAwait(false);

                    case "rank" when args.Length > 3:
                        return await rank(database, output, actor, args[1], double.Parse(args[2], CultureInfo.InvariantCulture), string.Join(' ', args[3..]), cancellation)
                            .ConfigureAwait(false);

                    case "unrank" when args.Length > 1:
                        return await unrank(database, output, actor, id(args[1]), note, cancellation).ConfigureAwait(false);

                    case "hide-plan" when args.Length > 1:
                        return await hidePlan(database, output, actor, args[1], note, cancellation).ConfigureAwait(false);

                    case "audit":
                        return await audit(database, output, args.Length > 1 ? int.Parse(args[1], CultureInfo.InvariantCulture) : 50, cancellation).ConfigureAwait(false);

                    default:
                        await output.WriteLineAsync(USAGE).ConfigureAwait(false);
                        return 2;
                }
            }
            catch (Exception e) when (e is FormatException or OverflowException)
            {
                await output.WriteLineAsync("Couldn't read that: " + e.Message).ConfigureAwait(false);
                return 2;
            }
            catch (IOException e)
            {
                await output.WriteLineAsync("Couldn't read the file: " + e.Message).ConfigureAwait(false);
                return 1;
            }
            catch (NpgsqlException e)
            {
                await output.WriteLineAsync("The database couldn't do that: " + e.Message).ConfigureAwait(false);
                return 1;
            }
        }

        private static long id(string text) => long.Parse(text, NumberStyles.None, CultureInfo.InvariantCulture);

        private static async Task<int> flagged(NpgsqlDataSource database, TextWriter output, int limit, CancellationToken cancellation)
        {
            await using var command = database.CreateCommand("""
                SELECT r.id, u.id, u.username, d.title, r.flags, r.accuracy, r.unstable_rate, r.taps_per_second, r.submitted_at
                FROM runs r JOIN users u ON u.id = r.user_id JOIN drills d ON d.id = r.drill_id
                WHERE r.status = 'flagged' ORDER BY r.submitted_at, r.id LIMIT $1
                """);
            command.Parameters.Add(new NpgsqlParameter { Value = Math.Clamp(limit, 1, 1000) });
            await using var r = await command.ExecuteReaderAsync(cancellation).ConfigureAwait(false);

            int count = 0;
            while (await r.ReadAsync(cancellation).ConfigureAwait(false))
            {
                count++;
                await output.WriteLineAsync(string.Create(CultureInfo.InvariantCulture,
                    $"run {r.GetInt64(0)}  player {r.GetInt64(1)} ({r.GetString(2)})  {r.GetString(3)}  [{string.Join(", ", r.GetFieldValue<string[]>(4))}]  "
                    + $"acc {r.GetDouble(5) * 100:0.00}%  UR {r.GetDouble(6):0}  {r.GetDouble(7):0.00} taps/s  {r.GetFieldValue<DateTimeOffset>(8):u}")).ConfigureAwait(false);
            }

            if (count == 0)
                await output.WriteLineAsync("Nothing waiting for review.").ConfigureAwait(false);
            return 0;
        }

        private static async Task<int> run(NpgsqlDataSource database, TextWriter output, long runId, CancellationToken cancellation)
        {
            await using var command = database.CreateCommand("""
                SELECT r.id, r.status, r.flags, u.id, u.username, u.osu_id, u.banned, d.id, d.title, r.od, r.completed, r.accuracy, r.keyed_accuracy,
                       r.unstable_rate, r.mean_error_ms, r.max_combo, r.wrong_keys, r.taps_per_second, r.top_bpm, r.client_version, length(r.log),
                       r.submitted_at,
                       (SELECT count(*) FROM runs o WHERE o.log_sha256 = r.log_sha256 AND o.drill_id = r.drill_id AND o.id <> r.id)
                FROM runs r JOIN users u ON u.id = r.user_id JOIN drills d ON d.id = r.drill_id WHERE r.id = $1
                """);
            command.Parameters.Add(new NpgsqlParameter { Value = runId });
            await using var r = await command.ExecuteReaderAsync(cancellation).ConfigureAwait(false);

            if (!await r.ReadAsync(cancellation).ConfigureAwait(false))
            {
                await output.WriteLineAsync($"No run {runId}.").ConfigureAwait(false);
                return 1;
            }

            var lines = new[]
            {
                $"run {r.GetInt64(0)}: {r.GetString(1)} [{string.Join(", ", r.GetFieldValue<string[]>(2))}]",
                $"player {r.GetInt64(3)} {r.GetString(4)} (osu! id {r.GetInt64(5)}){(r.GetBoolean(6) ? " BANNED" : string.Empty)}",
                $"drill {r.GetInt64(7)} {r.GetString(8)} at OD {r.GetDouble(9)}, {(r.GetBoolean(10) ? "finished" : "stopped")}",
                $"accuracy {r.GetDouble(11) * 100:0.00}% (keyed {r.GetDouble(12) * 100:0.00}%), UR {r.GetDouble(13):0.0}, mean {r.GetDouble(14):+0.0;-0.0} ms, "
                + $"max combo {r.GetInt32(15)}, wrong keys {r.GetInt32(16)}, {r.GetDouble(17):0.00} taps/s, top BPM {r.GetDouble(18):0.#}",
                $"client {r.GetString(19)}, log {r.GetInt32(20)} bytes, submitted {r.GetFieldValue<DateTimeOffset>(21):u}, same log from others: {r.GetInt64(22)}",
            };

            foreach (string line in lines)
                await output.WriteLineAsync(line).ConfigureAwait(false);
            return 0;
        }

        private static async Task<int> setStatus(NpgsqlDataSource database, TextWriter output, string actor, long runId, string status, string action, string note,
                                                 CancellationToken cancellation)
        {
            await using var command = database.CreateCommand("UPDATE runs SET status = $2 WHERE id = $1 RETURNING id");
            command.Parameters.Add(new NpgsqlParameter { Value = runId });
            command.Parameters.Add(new NpgsqlParameter { Value = status });

            if (await command.ExecuteScalarAsync(cancellation).ConfigureAwait(false) == null)
            {
                await output.WriteLineAsync($"No run {runId}.").ConfigureAwait(false);
                return 1;
            }

            await Audit.WriteAsync(database, actor, action, $"run:{runId}", note, cancellation).ConfigureAwait(false);
            await output.WriteLineAsync($"Run {runId} is now {status}.").ConfigureAwait(false);
            return 0;
        }

        private static async Task<int> hidePlan(NpgsqlDataSource database, TextWriter output, string actor, string code, string note, CancellationToken cancellation)
        {
            if (!Offbeat.Core.Training.PlanShare.IsPublishedCode(code, out string normalised))
            {
                await output.WriteLineAsync($"\"{code}\" isn't a plan code.").ConfigureAwait(false);
                return 2;
            }

            await using var command = database.CreateCommand("UPDATE shared_plans SET hidden = true WHERE code = $1 RETURNING code");
            command.Parameters.Add(new NpgsqlParameter { Value = normalised });
            if (await command.ExecuteScalarAsync(cancellation).ConfigureAwait(false) == null)
            {
                await output.WriteLineAsync($"No plan {normalised}.").ConfigureAwait(false);
                return 1;
            }

            await Audit.WriteAsync(database, actor, "plan-hidden", $"plan:{normalised}", note, cancellation).ConfigureAwait(false);
            await output.WriteLineAsync($"Plan {normalised} is hidden.").ConfigureAwait(false);
            return 0;
        }

        private static async Task<int> setBanned(NpgsqlDataSource database, TextWriter output, string actor, long playerId, bool banned, string note,
                                                 CancellationToken cancellation)
        {
            await using (var command = database.CreateCommand("UPDATE users SET banned = $2 WHERE id = $1 RETURNING username"))
            {
                command.Parameters.Add(new NpgsqlParameter { Value = playerId });
                command.Parameters.Add(new NpgsqlParameter { Value = banned });

                if (await command.ExecuteScalarAsync(cancellation).ConfigureAwait(false) is not string name)
                {
                    await output.WriteLineAsync($"No player {playerId}.").ConfigureAwait(false);
                    return 1;
                }

                await output.WriteLineAsync($"{name} ({playerId}) is {(banned ? "banned" : "no longer banned")}.").ConfigureAwait(false);
            }

            // A ban ends their sessions now, rather than at their next request.
            if (banned)
            {
                await using var sessions = database.CreateCommand("DELETE FROM sessions WHERE user_id = $1");
                sessions.Parameters.Add(new NpgsqlParameter { Value = playerId });
                await sessions.ExecuteNonQueryAsync(cancellation).ConfigureAwait(false);
            }

            await Audit.WriteAsync(database, actor, banned ? "player-banned" : "player-unbanned", $"player:{playerId}", note, cancellation).ConfigureAwait(false);
            return 0;
        }

        private static async Task<int> drills(NpgsqlDataSource database, TextWriter output, CancellationToken cancellation)
        {
            await using var command = database.CreateCommand("""
                SELECT d.id, d.title, d.od, d.ranked, c.ends_at,
                       (SELECT count(DISTINCT user_id) FROM runs r WHERE r.drill_id = d.id AND r.status = 'ok' AND r.completed)
                FROM drills d LEFT JOIN challenges c ON c.drill_id = d.id ORDER BY d.id
                """);
            await using var r = await command.ExecuteReaderAsync(cancellation).ConfigureAwait(false);
            while (await r.ReadAsync(cancellation).ConfigureAwait(false))
            {
                string state = !r.GetBoolean(3) ? "retired" : r.IsDBNull(4) ? "ranked" : r.GetFieldValue<DateTimeOffset>(4) > DateTimeOffset.UtcNow ? "challenge" : "past challenge";
                await output.WriteLineAsync(string.Create(CultureInfo.InvariantCulture,
                    $"drill {r.GetInt64(0)}  {state}  OD {r.GetDouble(2)}  {r.GetInt64(5)} players  {r.GetString(1)}")).ConfigureAwait(false);
            }

            return 0;
        }

        private static async Task<int> rank(NpgsqlDataSource database, TextWriter output, string actor, string specFile, double od, string title,
                                            CancellationToken cancellation)
        {
            if (od is < 0 or > 10 || !double.IsFinite(od))
                throw new FormatException("OD runs from 0 to 10.");

            // Checked the way submissions will be: it must read and generate.
            var spec = DrillJson.Deserialize(await File.ReadAllTextAsync(specFile, cancellation).ConfigureAwait(false));
            spec.Generate();

            await using var command = database.CreateCommand("INSERT INTO drills (title, spec, od, ranked) VALUES ($1, $2::jsonb, $3, true) RETURNING id");
            command.Parameters.Add(new NpgsqlParameter { Value = title });
            command.Parameters.Add(new NpgsqlParameter { Value = DrillJson.Serialize(spec) });
            command.Parameters.Add(new NpgsqlParameter { Value = od });
            long drillId = (long)(await command.ExecuteScalarAsync(cancellation).ConfigureAwait(false))!;

            await Audit.WriteAsync(database, actor, "drill-ranked", $"drill:{drillId}", title, cancellation).ConfigureAwait(false);
            await output.WriteLineAsync($"Drill {drillId} is ranked: {title} ({spec.Describe()}, OD {od.ToString(CultureInfo.InvariantCulture)}).").ConfigureAwait(false);
            return 0;
        }

        private static async Task<int> unrank(NpgsqlDataSource database, TextWriter output, string actor, long drillId, string note, CancellationToken cancellation)
        {
            // This week's challenge is what every client shows: it retires itself when its week ends.
            await using (var challenge = database.CreateCommand("SELECT 1 FROM challenges WHERE drill_id = $1 AND starts_at <= now() AND now() < ends_at"))
            {
                challenge.Parameters.Add(new NpgsqlParameter { Value = drillId });
                if (await challenge.ExecuteScalarAsync(cancellation).ConfigureAwait(false) != null)
                {
                    await output.WriteLineAsync($"Drill {drillId} is this week's challenge; it stops taking runs when the week ends.").ConfigureAwait(false);
                    return 1;
                }
            }

            await using var command = database.CreateCommand("UPDATE drills SET ranked = false WHERE id = $1 RETURNING title");
            command.Parameters.Add(new NpgsqlParameter { Value = drillId });
            if (await command.ExecuteScalarAsync(cancellation).ConfigureAwait(false) is not string title)
            {
                await output.WriteLineAsync($"No drill {drillId}.").ConfigureAwait(false);
                return 1;
            }

            await Audit.WriteAsync(database, actor, "drill-unranked", $"drill:{drillId}", note, cancellation).ConfigureAwait(false);
            await output.WriteLineAsync($"Drill {drillId} ({title}) takes no more runs; its board stays readable.").ConfigureAwait(false);
            return 0;
        }

        private static async Task<int> audit(NpgsqlDataSource database, TextWriter output, int limit, CancellationToken cancellation)
        {
            await using var command = database.CreateCommand("SELECT at, actor, action, target, detail::text FROM audit_log ORDER BY at DESC, id DESC LIMIT $1");
            command.Parameters.Add(new NpgsqlParameter { Value = Math.Clamp(limit, 1, 1000) });
            await using var r = await command.ExecuteReaderAsync(cancellation).ConfigureAwait(false);
            while (await r.ReadAsync(cancellation).ConfigureAwait(false))
            {
                await output.WriteLineAsync(string.Create(CultureInfo.InvariantCulture,
                    $"{r.GetFieldValue<DateTimeOffset>(0):u}  {r.GetString(1)}  {r.GetString(2)}  {(r.IsDBNull(3) ? string.Empty : r.GetString(3))}  {(r.IsDBNull(4) ? string.Empty : r.GetString(4))}"))
                    .ConfigureAwait(false);
            }

            return 0;
        }
    }

    /// <summary>The audit log: who did what to what, and why.</summary>
    internal static class Audit
    {
        public static async Task WriteAsync(NpgsqlDataSource database, string actor, string action, string target, string note, CancellationToken cancellation)
        {
            await using var command = database.CreateCommand("INSERT INTO audit_log (actor, action, target, detail) VALUES ($1, $2, $3, $4::jsonb)");
            command.Parameters.Add(new NpgsqlParameter { Value = actor });
            command.Parameters.Add(new NpgsqlParameter { Value = action });
            command.Parameters.Add(new NpgsqlParameter { Value = target });
            command.Parameters.Add(new NpgsqlParameter { Value = JsonSerializer.Serialize(new Dictionary<string, string> { ["note"] = note }, AdminJsonContext.Default.DictionaryStringString) });
            await command.ExecuteNonQueryAsync(cancellation).ConfigureAwait(false);
        }
    }

    [System.Text.Json.Serialization.JsonSerializable(typeof(Dictionary<string, string>))]
    internal sealed partial class AdminJsonContext : System.Text.Json.Serialization.JsonSerializerContext
    {
    }
}
