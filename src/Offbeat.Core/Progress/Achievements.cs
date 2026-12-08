using System;
using System.Collections.Generic;
using System.Linq;
using Offbeat.Core.Drills;

namespace Offbeat.Core.Progress
{
    /// <summary>A run as achievements see it: when, what, how it went.</summary>
    public sealed record AchievementRun(DateTimeOffset At, DrillSpec Spec, DrillSummary Summary);

    /// <summary>Everything achievements are worked out from.</summary>
    /// <param name="Runs">Every run, any order.</param>
    /// <param name="PractiseDays">The local day of each run (for streaks).</param>
    /// <param name="OffsetTests">When each offset test was finished.</param>
    /// <param name="PlansFinished">When each training plan was finished (its last session).</param>
    /// <param name="Zone">The time zone <paramref name="PractiseDays"/> are in (streaks are dated in it); UTC if null.</param>
    public sealed record AchievementHistory(
        IReadOnlyList<AchievementRun> Runs,
        IReadOnlyList<DateOnly> PractiseDays,
        IReadOnlyList<DateTimeOffset> OffsetTests,
        IReadOnlyList<DateTimeOffset> PlansFinished,
        TimeZoneInfo? Zone = null);

    /// <summary>An achievement: what it's called and what earns it.</summary>
    public sealed record Achievement(string Id, string Title, string Description);

    /// <summary>An achievement earned, and when (the first time).</summary>
    public sealed record Earned(Achievement Achievement, DateTimeOffset At);

    /// <summary>
    /// Milestones, worked out afresh from the history each time (so they're never out of step with it, and need nothing
    /// stored). Runs count only when finished; a drill counts at a tempo only if it was played well enough to mean it.
    /// </summary>
    public static class Achievements
    {
        /// <summary>Accuracy a tempo milestone needs: holding the tempo, not mashing through it.</summary>
        public const double TEMPO_ACCURACY = 0.9;

        /// <summary>Notes a UR milestone needs, so a handful of lucky hits doesn't count.</summary>
        public const int UR_MIN_HITS = 128;

        private static readonly (Achievement Achievement, Func<AchievementHistory, DateTimeOffset?> EarnedAt)[] all =
        {
            (new Achievement("first-drill", "Off the mark", "Finish your first drill."), h => firstRun(h, _ => true)),
            (new Achievement("offset", "Dialled in", "Finish an offset test."), h => h.OffsetTests.Count > 0 ? h.OffsetTests.Min() : null),
            (new Achievement("stream-180", "Stream 180", "Finish a stream of 64 notes or more at 180 BPM, with 90% accuracy."), h => stream(h, 180)),
            (new Achievement("stream-200", "Stream 200", "Finish a stream of 64 notes or more at 200 BPM, with 90% accuracy."), h => stream(h, 200)),
            (new Achievement("stream-230", "Stream 230", "Finish a stream of 64 notes or more at 230 BPM, with 90% accuracy."), h => stream(h, 230)),
            (new Achievement("deathstream", "The long haul", "Finish a deathstream of a minute or more at 150 BPM or faster, with 90% accuracy."),
                h => firstRun(h, r => r.Spec is DeathstreamDrill { Seconds: >= 60, StartBpm: >= 150, EndBpm: >= 150 } && r.Summary.Accuracy >= TEMPO_ACCURACY)),
            (new Achievement("ur-80", "Steady hands", $"Finish a drill of {UR_MIN_HITS}+ hits with a UR under 80, at 90% accuracy."), h => steady(h, 80)),
            (new Achievement("ur-60", "Metronomic", $"Finish a drill of {UR_MIN_HITS}+ hits with a UR under 60, at 90% accuracy."), h => steady(h, 60)),
            (new Achievement("speed-12", "Quick", "Tap 12 times a second over a speed test of 10 s or 100 taps (a 180 BPM stream)."), h => speed(h, 12)),
            (new Achievement("speed-15", "Quicker", "Tap 15 times a second over a speed test of 10 s or 100 taps (225 BPM)."), h => speed(h, 15)),

            // A ladder stopped after clearing 220 still cleared it.
            (new Achievement("ladder-220", "Up the ladder", "Clear 220 BPM on a BPM ladder."),
                h => h.Runs.Where(r => r.Spec is BpmLadderDrill && r.Summary.TopBpm >= 220).Select(r => (DateTimeOffset?)r.At).Min()),
            (new Achievement("streak-7", "A week straight", "Practise seven days in a row."), h => streak(h, 7)),
            (new Achievement("streak-30", "A month straight", "Practise thirty days in a row."), h => streak(h, 30)),
            (new Achievement("runs-100", "Hundred", "Finish 100 drills."), h => nth(h, 100)),
            (new Achievement("runs-1000", "Thousand", "Finish 1,000 drills."), h => nth(h, 1000)),
            (new Achievement("plan", "Followed through", "Finish every session of a training plan."), h => h.PlansFinished.Count > 0 ? h.PlansFinished.Min() : null),
        };

        /// <summary>Every achievement, in the order they're shown.</summary>
        public static IReadOnlyList<Achievement> ALL { get; } = all.Select(a => a.Achievement).ToArray();

        /// <summary>The achievements earned, with when.</summary>
        public static IReadOnlyList<Earned> Of(AchievementHistory history)
        {
            ArgumentNullException.ThrowIfNull(history);
            return all.Select(a => a.EarnedAt(history) is DateTimeOffset at ? new Earned(a.Achievement, at) : null).OfType<Earned>().ToList();
        }

        /// <summary>Runs finished, and actually played: a chart left to run out untouched still "finishes".</summary>
        private static IEnumerable<AchievementRun> finished(AchievementHistory h) =>
            h.Runs.Where(r => r.Summary.Completed && (r.Spec is SpeedTestDrill ? r.Summary.Taps > 0 : r.Summary.Great + r.Summary.Ok + r.Summary.Meh > 0));

        private static DateTimeOffset? speed(AchievementHistory h, double tapsPerSecond) =>
            firstRun(h, r => r.Spec is SpeedTestDrill { Seconds: >= 10 } or SpeedTestDrill { Taps: >= 100 } && r.Summary.TapsPerSecond >= tapsPerSecond);

        private static DateTimeOffset? firstRun(AchievementHistory h, Func<AchievementRun, bool> earns) =>
            finished(h).Where(earns).Select(r => (DateTimeOffset?)r.At).Min();

        private static DateTimeOffset? stream(AchievementHistory h, double bpm) =>
            firstRun(h, r => r.Spec is StreamDrill s && s.Bpm >= bpm && s.Notes >= 64 && r.Summary.Accuracy >= TEMPO_ACCURACY);

        private static DateTimeOffset? steady(AchievementHistory h, double ur) =>
            firstRun(h, r => r.Spec is not SpeedTestDrill && r.Summary.Great + r.Summary.Ok + r.Summary.Meh >= UR_MIN_HITS && r.Summary.UnstableRate < ur
                             && r.Summary.Accuracy >= TEMPO_ACCURACY);

        private static DateTimeOffset? nth(AchievementHistory h, int count)
        {
            var times = finished(h).Select(r => r.At).Order().ToList();
            return times.Count >= count ? times[count - 1] : null;
        }

        /// <summary>The day a run of <paramref name="days"/> days in a row was first reached (midday there, in the history's zone).</summary>
        private static DateTimeOffset? streak(AchievementHistory h, int days)
        {
            int run = 0;
            DateOnly? previous = null;
            foreach (var day in h.PractiseDays.Distinct().Order())
            {
                run = previous is DateOnly p && p.AddDays(1) == day ? run + 1 : 1;
                previous = day;
                if (run >= days)
                {
                    var noon = day.ToDateTime(new TimeOnly(12, 0));
                    return new DateTimeOffset(noon, (h.Zone ?? TimeZoneInfo.Utc).GetUtcOffset(noon));
                }
            }

            return null;
        }
    }
}
