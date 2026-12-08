using System;
using System.Collections.Generic;
using System.Reflection;
using Microsoft.Data.Sqlite;
using Offbeat.Core.Drills;

namespace Offbeat.Game.Store
{
    /// <summary>A stored drill run, without its tap log.</summary>
    /// <param name="Id">Its row.</param>
    /// <param name="CreatedAt">When it was played.</param>
    /// <param name="Spec">The drill, seed included.</param>
    /// <param name="OverallDifficulty">The OD it was judged at.</param>
    /// <param name="Summary">Its numbers.</param>
    /// <param name="ProfileId">The hardware profile it was played on, if known.</param>
    public sealed record StoredRun(long Id, DateTimeOffset CreatedAt, DrillSpec Spec, double OverallDifficulty, DrillSummary Summary, long? ProfileId);

    /// <summary>
    /// Every drill run, kept locally (offline-first): its numbers for history and personal bests, and its raw tap log so it
    /// can be re-scored (and later submitted) exactly.
    /// </summary>
    public sealed class RunStore
    {
        private const string columns = "id, created_at, spec, od, completed, accuracy, unstable_rate, mean_error_ms, max_combo, great, ok, meh, miss, "
                                       + "taps, taps_per_second, top_bpm, profile_id, wrong_keys, stray_taps, top_set_ur, keyed_accuracy";

        private static readonly string client_version =
            typeof(RunStore).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";

        private readonly LocalDatabase database;

        public RunStore(LocalDatabase database)
        {
            this.database = database ?? throw new ArgumentNullException(nameof(database));
        }

        /// <summary>Whether runs can be stored (false on an old, unmigrated stand-in database).</summary>
        public bool IsAvailable => database.Version >= 5;

        /// <summary>Whether what's stored only lasts this session.</summary>
        public bool IsTemporary => database.IsTemporary;

        /// <summary>
        /// Which runs count as the same drill for personal bests: the same settings, whatever the seed (a rhythm drill with
        /// a different random pattern is still the same drill), at the same OD (which changes accuracy).
        /// </summary>
        public static string DrillKey(DrillSpec spec)
        {
            ArgumentNullException.ThrowIfNull(spec);
            return DrillJson.Serialize(spec with { Seed = 0 });
        }

        /// <summary>Stores a run.</summary>
        public StoredRun Save(DrillRun run, HardwareProfile? profile)
        {
            ArgumentNullException.ThrowIfNull(run);
            ensureAvailable();

            var summary = DrillSummary.Of(run);
            var now = DateTimeOffset.FromUnixTimeMilliseconds(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            byte[] log = DrillLog.Write(run);

            long id = database.Use(c =>
            {
                using var command = c.CreateCommand();
                command.CommandText = """
                    INSERT INTO drill_runs (profile_id, created_at, drill_key, spec, od, completed, accuracy, unstable_rate, mean_error_ms,
                                            max_combo, great, ok, meh, miss, taps, taps_per_second, top_bpm, wrong_keys, stray_taps, top_set_ur,
                                            keyed_accuracy, offset_ns, client_version, log)
                    VALUES ($profile, $at, $key, $spec, $od, $completed, $accuracy, $ur, $mean, $combo, $great, $ok, $meh, $miss, $taps,
                            $tps, $top, $wrong, $stray, $topUr, $keyed, $offset, $version, $log)
                    RETURNING id
                    """;
                command.Parameters.AddWithValue("$profile", (object?)profile?.Id ?? DBNull.Value);
                command.Parameters.AddWithValue("$at", now.ToUnixTimeMilliseconds());
                command.Parameters.AddWithValue("$key", DrillKey(run.Spec));
                command.Parameters.AddWithValue("$spec", DrillJson.Serialize(run.Spec));
                command.Parameters.AddWithValue("$od", run.OverallDifficulty);
                command.Parameters.AddWithValue("$completed", summary.Completed ? 1 : 0);
                command.Parameters.AddWithValue("$accuracy", summary.Accuracy);
                command.Parameters.AddWithValue("$ur", summary.UnstableRate);
                command.Parameters.AddWithValue("$mean", summary.MeanErrorMs);
                command.Parameters.AddWithValue("$combo", summary.MaxCombo);
                command.Parameters.AddWithValue("$great", summary.Great);
                command.Parameters.AddWithValue("$ok", summary.Ok);
                command.Parameters.AddWithValue("$meh", summary.Meh);
                command.Parameters.AddWithValue("$miss", summary.Miss);
                command.Parameters.AddWithValue("$taps", summary.Taps);
                command.Parameters.AddWithValue("$tps", summary.TapsPerSecond);
                command.Parameters.AddWithValue("$top", summary.TopBpm);
                command.Parameters.AddWithValue("$wrong", summary.WrongKeys);
                command.Parameters.AddWithValue("$stray", summary.StrayTaps);
                command.Parameters.AddWithValue("$topUr", summary.TopSetUnstableRate);
                command.Parameters.AddWithValue("$keyed", summary.KeyedAccuracy);
                command.Parameters.AddWithValue("$offset", run.OffsetNanos);
                command.Parameters.AddWithValue("$version", client_version);
                command.Parameters.AddWithValue("$log", log);
                return (long)command.ExecuteScalar()!;
            });

            return new StoredRun(id, now, run.Spec, run.OverallDifficulty, summary, profile?.Id);
        }

        /// <summary>The best finished run of the same drill at the same OD (see <see cref="DrillKey"/>), or null if there isn't one.</summary>
        /// <param name="spec">The drill.</param>
        /// <param name="overallDifficulty">The OD.</param>
        /// <param name="before">Only runs stored before this one (to show an old run against the best of its time).</param>
        public StoredRun? PersonalBest(DrillSpec spec, double overallDifficulty, long? before = null)
        {
            ArgumentNullException.ThrowIfNull(spec);
            if (!IsAvailable)
                return null;

            StoredRun? best = null;
            foreach (var run in query("WHERE drill_key = $key AND od = $od AND completed = 1 AND ($before IS NULL OR id < $before) ORDER BY created_at, id", c =>
                     {
                         c.Parameters.AddWithValue("$key", DrillKey(spec));
                         c.Parameters.AddWithValue("$od", overallDifficulty);
                         c.Parameters.AddWithValue("$before", (object?)before ?? DBNull.Value);
                     }))
            {
                // Earliest wins a tie: a best is only beaten by doing better.
                if (best == null || run.Summary.IsBetterThan(best.Summary, spec))
                    best = run;
            }

            return best;
        }

        /// <summary>The most recent runs, newest first.</summary>
        public IReadOnlyList<StoredRun> Recent(int count)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);
            if (!IsAvailable)
                return Array.Empty<StoredRun>();

            return query("ORDER BY created_at DESC, id DESC LIMIT $count", c => c.Parameters.AddWithValue("$count", count));
        }

        /// <summary>When each run was played (cheaper than loading them all), for streaks and the activity calendar.</summary>
        public IReadOnlyList<DateTimeOffset> PlayedAt() => !IsAvailable ? Array.Empty<DateTimeOffset>() : database.Use(c =>
        {
            using var command = c.CreateCommand();
            command.CommandText = "SELECT created_at FROM drill_runs";
            using var r = command.ExecuteReader();
            var times = new List<DateTimeOffset>();
            while (r.Read())
                times.Add(DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(0)));
            return times;
        });

        /// <summary>Every run, oldest first.</summary>
        public IReadOnlyList<StoredRun> All() => !IsAvailable ? Array.Empty<StoredRun>() : query("ORDER BY created_at, id", _ => { });

        /// <summary>Finished runs of the same drill (see <see cref="DrillKey"/>), at any OD, oldest first.</summary>
        public IReadOnlyList<StoredRun> History(DrillSpec spec)
        {
            ArgumentNullException.ThrowIfNull(spec);
            if (!IsAvailable)
                return Array.Empty<StoredRun>();

            return query("WHERE drill_key = $key AND completed = 1 ORDER BY created_at, id", c => c.Parameters.AddWithValue("$key", DrillKey(spec)));
        }

        /// <summary>The drills played, most recently played first, with how many finished runs each has.</summary>
        public IReadOnlyList<(DrillSpec Spec, int Runs)> Drills()
        {
            if (!IsAvailable)
                return Array.Empty<(DrillSpec, int)>();

            return database.Use(c =>
            {
                using var command = c.CreateCommand();
                command.CommandText = "SELECT drill_key, COUNT(*) FROM drill_runs WHERE completed = 1 "
                                      + "GROUP BY drill_key ORDER BY MAX(created_at) DESC, MAX(id) DESC";
                using var r = command.ExecuteReader();

                var drills = new List<(DrillSpec, int)>();
                while (r.Read())
                {
                    try
                    {
                        drills.Add((DrillJson.Deserialize(r.GetString(0)), r.GetInt32(1)));
                    }
                    catch (FormatException)
                    {
                    }
                }

                return drills;
            });
        }

        /// <summary>Marks a run as a ranked drill's, to be sent to <paramref name="server"/>.</summary>
        public void MarkRanked(long id, long rankedDrillId, string server) => database.Use(c =>
        {
            using var command = c.CreateCommand();
            command.CommandText = "UPDATE drill_runs SET ranked_drill_id = $drill, ranked_server = $server, submission = 'pending' WHERE id = $id";
            command.Parameters.AddWithValue("$drill", rankedDrillId);
            command.Parameters.AddWithValue("$server", server);
            command.Parameters.AddWithValue("$id", id);
            return command.ExecuteNonQuery();
        });

        /// <summary>Marks a run to be checked against <paramref name="server"/>'s ranked drills once they can be listed.</summary>
        public void MarkUnchecked(long id, string server) => database.Use(c =>
        {
            using var command = c.CreateCommand();
            command.CommandText = "UPDATE drill_runs SET ranked_server = $server, submission = 'unchecked' WHERE id = $id";
            command.Parameters.AddWithValue("$server", server);
            command.Parameters.AddWithValue("$id", id);
            return command.ExecuteNonQuery();
        });

        /// <summary>Runs still to be checked against <paramref name="server"/>'s ranked drills, oldest first.</summary>
        public IReadOnlyList<StoredRun> Unchecked(string server) => !IsAvailable ? Array.Empty<StoredRun>()
            : query("WHERE submission = 'unchecked' AND ranked_server = $server ORDER BY created_at, id", c => c.Parameters.AddWithValue("$server", server));

        /// <summary>Records how sending a run went: "pending", "ok", "flagged", "duplicate", or "error: …".</summary>
        public void SetSubmission(long id, string state) => database.Use(c =>
        {
            using var command = c.CreateCommand();
            command.CommandText = "UPDATE drill_runs SET submission = $state WHERE id = $id";
            command.Parameters.AddWithValue("$state", state);
            command.Parameters.AddWithValue("$id", id);
            return command.ExecuteNonQuery();
        });

        /// <summary>A run's submission state, or null if it isn't a ranked drill's.</summary>
        public string? Submission(long id) => database.Use(c =>
        {
            using var command = c.CreateCommand();
            command.CommandText = "SELECT submission FROM drill_runs WHERE id = $id";
            command.Parameters.AddWithValue("$id", id);
            return command.ExecuteScalar() as string;
        });

        /// <summary>Runs of ranked drills still to be sent to <paramref name="server"/>, oldest first: (run, ranked drill).</summary>
        public IReadOnlyList<(long Id, long RankedDrillId)> PendingSubmissions(string server) => !IsAvailable ? Array.Empty<(long, long)>() : database.Use(c =>
        {
            using var command = c.CreateCommand();
            command.CommandText = "SELECT id, ranked_drill_id FROM drill_runs WHERE submission = 'pending' AND ranked_server = $server ORDER BY created_at, id";
            command.Parameters.AddWithValue("$server", server);
            using var r = command.ExecuteReader();

            var pending = new List<(long, long)>();
            while (r.Read())
                pending.Add((r.GetInt64(0), r.GetInt64(1)));
            return pending;
        });

        /// <summary>A run's raw record, as submitted: its OD, whether it was finished, and its tap log.</summary>
        public (double OverallDifficulty, bool Completed, byte[] Log)? Raw(long id) => database.Use(c =>
        {
            using var command = c.CreateCommand();
            command.CommandText = "SELECT od, completed, log FROM drill_runs WHERE id = $id";
            command.Parameters.AddWithValue("$id", id);
            using var r = command.ExecuteReader();
            return r.Read() ? (r.GetDouble(0), r.GetInt32(1) != 0, (byte[])r.GetValue(2)) : ((double, bool, byte[])?)null;
        });

        /// <summary>Loads a run in full, re-scored from its log (so its judgements are exactly the judge's).</summary>
        /// <returns>Null if there's no such run.</returns>
        /// <exception cref="FormatException">Its spec or log can't be read.</exception>
        public DrillRun? Load(long id)
        {
            if (!IsAvailable)
                return null;

            var (specJson, od, completed, log, offset) = database.Use(c =>
            {
                using var command = c.CreateCommand();
                command.CommandText = "SELECT spec, od, completed, log, offset_ns FROM drill_runs WHERE id = $id";
                command.Parameters.AddWithValue("$id", id);
                using var r = command.ExecuteReader();
                return r.Read()
                    ? (Spec: r.GetString(0), Od: r.GetDouble(1), Completed: r.GetInt32(2) != 0, Log: (byte[])r.GetValue(3), Offset: r.GetInt64(4))
                    : default;
            });

            if (specJson == null)
                return null;

            return DrillLog.Rescore(DrillJson.Deserialize(specJson), od, DrillLog.Read(log), completed) with { OffsetNanos = offset };
        }

        private List<StoredRun> query(string where, Action<SqliteCommand> bind) => database.Use(c =>
        {
            using var command = c.CreateCommand();
            command.CommandText = $"SELECT {columns} FROM drill_runs {where}";
            bind(command);
            using var r = command.ExecuteReader();

            var runs = new List<StoredRun>();
            while (r.Read())
            {
                DrillSpec spec;
                try
                {
                    spec = DrillJson.Deserialize(r.GetString(2));
                }
                catch (FormatException)
                {
                    continue; // from a newer Offbeat, or damaged: leave it out rather than fail the list
                }

                var summary = new DrillSummary(r.GetDouble(5), r.GetDouble(6), r.GetDouble(7), r.GetInt32(8), r.GetInt32(9), r.GetInt32(10),
                    r.GetInt32(11), r.GetInt32(12), r.GetInt32(13), r.GetDouble(14), r.GetDouble(15), r.GetInt32(4) != 0,
                    r.GetInt32(17), r.GetInt32(18), r.GetDouble(19), r.GetDouble(20));

                // A number that isn't (damage, or a future bug) would never lose a comparison: leave the row out.
                if (!double.IsFinite(summary.Accuracy) || !double.IsFinite(summary.UnstableRate) || !double.IsFinite(summary.MeanErrorMs)
                    || !double.IsFinite(summary.TapsPerSecond) || !double.IsFinite(summary.TopBpm) || !double.IsFinite(summary.TopSetUnstableRate) || !double.IsFinite(summary.KeyedAccuracy))
                    continue;
                runs.Add(new StoredRun(r.GetInt64(0), DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(1)), spec, r.GetDouble(3), summary,
                    r.IsDBNull(16) ? null : r.GetInt64(16)));
            }

            return runs;
        });

        private void ensureAvailable()
        {
            if (!IsAvailable)
                throw new InvalidOperationException("Progress storage isn't available this session.");
        }
    }
}
