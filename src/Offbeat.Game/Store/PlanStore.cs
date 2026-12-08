using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Data.Sqlite;
using Offbeat.Core.Training;

namespace Offbeat.Game.Store
{
    /// <summary>A plan as the player knows it: a starter plan or one of their own.</summary>
    /// <param name="Key">"starter:{name}" or "mine:{id}": what progress is recorded against.</param>
    /// <param name="Plan">The plan.</param>
    /// <param name="Id">The stored plan's row, for the player's own; null for starter plans.</param>
    public sealed record PlanEntry(string Key, TrainingPlan Plan, long? Id)
    {
        public bool IsStarter => Id == null;
    }

    /// <summary>A session done: when, and how many of its targets were met.</summary>
    public sealed record SessionDone(int SessionIndex, DateTimeOffset CompletedAt, int TargetsMet, int Targets);

    /// <summary>Training plans: the starter ones, the player's own, which one they're following, and how far they've got.</summary>
    public sealed class PlanStore
    {
        private const string active_setting = "plan.active";

        private readonly LocalDatabase database;

        public PlanStore(LocalDatabase database)
        {
            this.database = database ?? throw new ArgumentNullException(nameof(database));
        }

        public bool IsAvailable => database.Version >= 6;

        /// <summary>Every plan: the starter ones, then the player's own by name.</summary>
        public IReadOnlyList<PlanEntry> All()
        {
            var plans = StarterPlans.ALL.Select(p => new PlanEntry("starter:" + p.Name, p, null)).ToList();
            if (!IsAvailable)
                return plans;

            database.Use(c =>
            {
                using var command = c.CreateCommand();
                command.CommandText = "SELECT id, plan FROM plans ORDER BY name";
                using var r = command.ExecuteReader();
                while (r.Read())
                {
                    try
                    {
                        plans.Add(new PlanEntry("mine:" + r.GetInt64(0).ToString(System.Globalization.CultureInfo.InvariantCulture), PlanJson.Deserialize(r.GetString(1)),
                            r.GetInt64(0)));
                    }
                    catch (FormatException)
                    {
                        // From a newer Offbeat, or damaged: left out rather than failing the list.
                    }
                }

                return 0;
            });

            return plans;
        }

        public PlanEntry? Find(string key) => All().FirstOrDefault(p => p.Key == key);

        /// <summary>Saves one of the player's own plans (new, or replacing <paramref name="id"/>).</summary>
        /// <exception cref="ArgumentException">It isn't valid, or the name is taken.</exception>
        public PlanEntry Save(TrainingPlan plan, long? id = null)
        {
            ArgumentNullException.ThrowIfNull(plan);
            plan.Validate();
            if (StarterPlans.ALL.Any(p => string.Equals(p.Name, plan.Name, StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException($"\"{plan.Name}\" is a starter plan's name. Choose another.", nameof(plan));
            if (!IsAvailable)
                throw new InvalidOperationException("Progress storage isn't available this session.");

            try
            {
                long saved = database.Use(c =>
                {
                    using var command = c.CreateCommand();
                    if (id is long existing)
                    {
                        command.CommandText = "UPDATE plans SET name = $name, plan = $plan WHERE id = $id RETURNING id";
                        command.Parameters.AddWithValue("$id", existing);
                    }
                    else
                    {
                        command.CommandText = "INSERT INTO plans (name, plan, created_at) VALUES ($name, $plan, $at) RETURNING id";
                        command.Parameters.AddWithValue("$at", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
                    }

                    command.Parameters.AddWithValue("$name", plan.Name);
                    command.Parameters.AddWithValue("$plan", PlanJson.Serialize(plan));
                    return command.ExecuteScalar() is long row ? row : throw new ArgumentException("That plan no longer exists.", nameof(id));
                });

                return new PlanEntry("mine:" + saved.ToString(System.Globalization.CultureInfo.InvariantCulture), plan, saved);
            }
            catch (SqliteException e) when (e.SqliteExtendedErrorCode == 2067)
            {
                throw new ArgumentException($"There's already a plan called \"{plan.Name}\".", nameof(plan), e);
            }
        }

        public void Delete(PlanEntry entry)
        {
            ArgumentNullException.ThrowIfNull(entry);
            if (entry.Id is not long id || !IsAvailable)
                return;

            database.Use(c =>
            {
                using var command = c.CreateCommand();
                command.CommandText = "DELETE FROM plans WHERE id = $id";
                command.Parameters.AddWithValue("$id", id);
                return command.ExecuteNonQuery();
            });

            // Row ids can be reused, so its progress mustn't carry over to a later plan.
            Restart(entry.Key);
            SetOverloads(entry.Key, false);

            if (ActiveKey == entry.Key)
                database.SetSetting(active_setting, string.Empty);
        }

        /// <summary>The plan the player is following, if any.</summary>
        public string? ActiveKey
        {
            get => database.GetSetting(active_setting) is { Length: > 0 } key ? key : null;
            set => database.SetSetting(active_setting, value ?? string.Empty);
        }

        public PlanEntry? Active => ActiveKey is string key ? Find(key) : null;

        /// <summary>Sessions done of a plan, oldest first.</summary>
        public IReadOnlyList<SessionDone> Done(string key)
        {
            if (!IsAvailable)
                return Array.Empty<SessionDone>();

            return database.Use(c =>
            {
                using var command = c.CreateCommand();
                command.CommandText = "SELECT session_index, completed_at, targets_met, targets FROM plan_sessions WHERE plan_key = $key ORDER BY completed_at, id";
                command.Parameters.AddWithValue("$key", key);
                using var r = command.ExecuteReader();

                var done = new List<SessionDone>();
                while (r.Read())
                    done.Add(new SessionDone(r.GetInt32(0), DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(1)), r.GetInt32(2), r.GetInt32(3)));
                return done;
            });
        }

        /// <summary>When every session (of any plan, restarted or not) was finished.</summary>
        public IReadOnlyList<DateTimeOffset> SessionsFinishedAt() => !IsAvailable ? Array.Empty<DateTimeOffset>() : database.Use(c =>
        {
            using var command = c.CreateCommand();
            command.CommandText = "SELECT completed_at FROM plan_sessions";
            using var r = command.ExecuteReader();
            var times = new List<DateTimeOffset>();
            while (r.Read())
                times.Add(DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(0)));
            return times;
        });

        /// <summary>Whether the plan adjusts its tempo as you go (see <see cref="Overload"/>).</summary>
        public bool Overloads(string key) => overloadingSince(key) != null;

        /// <summary>Turns adjusting on or off. Turning it on counts only sessions from then on.</summary>
        public void SetOverloads(string key, bool on)
        {
            if (on == Overloads(key))
                return;

            database.SetSetting("plan.overload." + key, on ? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString(System.Globalization.CultureInfo.InvariantCulture) : string.Empty);
        }

        /// <summary>The tempo change for the plan's next session: 0 unless it adjusts as you go, from sessions since it was turned on.</summary>
        public int TempoAdjustment(string key) => overloadingSince(key) is DateTimeOffset since
            ? Overload.Adjustment(Done(key).Where(d => d.CompletedAt > since).Select(d => (d.TargetsMet, d.Targets)))
            : 0;

        private DateTimeOffset? overloadingSince(string key) =>
            long.TryParse(database.GetSetting("plan.overload." + key), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out long ms)
                ? DateTimeOffset.FromUnixTimeMilliseconds(ms)
                : null;

        /// <summary>When plans were finished (their last session recorded), oldest first.</summary>
        public IReadOnlyList<DateTimeOffset> PlansFinishedAt() => database.Version < 7 ? Array.Empty<DateTimeOffset>() : database.Use(c =>
        {
            using var command = c.CreateCommand();
            command.CommandText = "SELECT finished_at FROM plans_finished ORDER BY finished_at";
            using var r = command.ExecuteReader();
            var finished = new List<DateTimeOffset>();
            while (r.Read())
                finished.Add(DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(0)));
            return finished;
        });

        /// <summary>The next session to do (past the last means the plan's finished).</summary>
        public int NextSession(string key)
        {
            var done = Done(key);
            return done.Count == 0 ? 0 : done.Max(d => d.SessionIndex) + 1;
        }

        /// <summary>Records a session as done.</summary>
        public void RecordSession(string key, int sessionIndex, int targetsMet, int targets)
        {
            if (!IsAvailable)
                return;

            database.Use(c =>
            {
                using var command = c.CreateCommand();
                command.CommandText = """
                    INSERT INTO plan_sessions (plan_key, session_index, completed_at, targets_met, targets) VALUES ($key, $index, $at, $met, $targets)
                    """;
                command.Parameters.AddWithValue("$key", key);
                command.Parameters.AddWithValue("$index", sessionIndex);
                command.Parameters.AddWithValue("$at", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
                command.Parameters.AddWithValue("$met", targetsMet);
                command.Parameters.AddWithValue("$targets", targets);
                return command.ExecuteNonQuery();
            });

            // Its last session: the plan's finished (as it stands now).
            if (database.Version >= 7 && Find(key) is PlanEntry plan && sessionIndex == plan.Plan.Sessions.Count - 1)
            {
                database.Use(c =>
                {
                    using var command = c.CreateCommand();
                    command.CommandText = "INSERT INTO plans_finished (plan_name, finished_at) VALUES ($name, $at)";
                    command.Parameters.AddWithValue("$name", plan.Plan.Name);
                    command.Parameters.AddWithValue("$at", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
                    return command.ExecuteNonQuery();
                });
            }
        }

        /// <summary>Starts a plan again from its first session (its history is kept).</summary>
        public void Restart(string key)
        {
            if (!IsAvailable)
                return;

            database.Use(c =>
            {
                using var command = c.CreateCommand();
                command.CommandText = "UPDATE plan_sessions SET plan_key = plan_key || ':done' WHERE plan_key = $key";
                command.Parameters.AddWithValue("$key", key);
                return command.ExecuteNonQuery();
            });
        }
    }
}
