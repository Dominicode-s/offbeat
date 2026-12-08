using System;
using System.Collections.Generic;
using System.Linq;
using Offbeat.Core.Progress;
using Offbeat.Core.Training;
using Offbeat.Game.Store;
using osu.Framework.Logging;

namespace Offbeat.Game.Progress
{
    /// <summary>Works out the player's achievements from their history, and which are new since they last looked.</summary>
    public sealed class AchievementTracker
    {
        public const string SEEN_SETTING = "achievements.seen";

        private readonly LocalDatabase? database;
        private readonly RunStore? runs;
        private readonly ProfileStore? profiles;
        private readonly PlanStore? plans;

        public AchievementTracker(LocalDatabase? database, RunStore? runs, ProfileStore? profiles, PlanStore? plans)
        {
            this.database = database;
            this.runs = runs;
            this.profiles = profiles;
            this.plans = plans;
        }

        /// <summary>The time zone days are counted in (for tests).</summary>
        public TimeZoneInfo Zone { get; init; } = TimeZoneInfo.Local;

        /// <summary>Everything earned so far.</summary>
        public IReadOnlyList<Earned> Earned()
        {
            try
            {
                var all = runs?.IsAvailable == true ? runs.All() : Array.Empty<StoredRun>();
                var history = new AchievementHistory(
                    all.Select(r => new AchievementRun(r.CreatedAt, r.Spec, r.Summary)).ToList(),
                    all.Select(r => PracticeCalendar.LocalDay(r.CreatedAt, Zone)).ToList(),
                    profiles?.Results().Select(r => r.CreatedAt).ToList() ?? (IReadOnlyList<DateTimeOffset>)Array.Empty<DateTimeOffset>(),
                    plans?.PlansFinishedAt() ?? Array.Empty<DateTimeOffset>(),
                    Zone);
                return Achievements.Of(history);
            }
            catch (Exception e) when (e is Microsoft.Data.Sqlite.SqliteException or InvalidOperationException or FormatException)
            {
                Logger.Error(e, "Couldn't work out achievements.");
                return Array.Empty<Earned>();
            }
        }

        /// <summary>
        /// The first time ever, takes everything already earned as seen (a long history shouldn't arrive as a flood). Call
        /// it before saving anything new (a screen does on load), so what the next run earns is still news.
        /// </summary>
        public void Prime()
        {
            if (database?.IsUsable != true || database.GetSetting(SEEN_SETTING) != null)
                return;
            database.SetSetting(SEEN_SETTING, string.Join(',', Earned().Select(e => e.Achievement.Id)));
        }

        /// <summary>Achievements earned since this was last asked, and remembers them as seen. Any thread.</summary>
        public IReadOnlyList<Earned> TakeNew()
        {
            var earned = Earned();
            if (database == null)
                return Array.Empty<Earned>();

            string? stored = database.GetSetting(SEEN_SETTING);
            var seen = (stored ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
            var fresh = stored == null ? new List<Earned>() : earned.Where(e => !seen.Contains(e.Achievement.Id)).ToList();

            if (stored == null || fresh.Count > 0)
                database.SetSetting(SEEN_SETTING, string.Join(',', earned.Select(e => e.Achievement.Id)));
            return fresh;
        }
    }
}
