using System;
using System.Collections.Generic;
using System.Linq;

namespace Offbeat.Core.Drills
{
    /// <summary>
    /// Signs a submitted run wasn't played by a person. A client can't be made tamper-proof, so the server re-scores every
    /// run from its raw taps and flags these for a human to review; it never deletes on them alone.
    /// </summary>
    /// <remarks>
    /// The thresholds are deliberately generous: a flag costs a real player a delay until review, so each one is set well
    /// past what people do. They're named so they can be tuned against real submissions.
    /// </remarks>
    public static class Plausibility
    {
        /// <summary>More taps than this inside any one second: well beyond the fastest human tapping (low twenties).</summary>
        public const int MAX_TAPS_PER_SECOND = 30;

        /// <summary>A UR below this over at least <see cref="STEADINESS_MIN_HITS"/> hits: the best players stream at about 50–70.</summary>
        public const double MIN_HUMAN_UNSTABLE_RATE = 20;

        public const int STEADINESS_MIN_HITS = 64;

        /// <summary>Taps more than this long after the chart's last note (or a speed test's limit) don't belong to the run.</summary>
        public static readonly long MAX_OVERRUN_NANOS = 30_000_000_000;

        /// <summary>
        /// If this share of a run's hit offsets fall on the same position of a 1 ms grid, the taps were likely generated, not
        /// recorded: real input timestamps (100 ns resolution) spread evenly.
        /// </summary>
        public const double MAX_GRID_SHARE = 0.5;

        public const int GRID_MIN_HITS = 64;

        /// <summary>The reasons to flag a run, if any (empty for a plausible one).</summary>
        public static IReadOnlyList<string> Check(DrillRun run)
        {
            ArgumentNullException.ThrowIfNull(run);
            var flags = new List<string>();

            if (run.Sets.Any(s => fastestSecond(s.Judge.Taps) > MAX_TAPS_PER_SECOND))
                flags.Add("inhuman-tap-rate");

            var offsets = run.Sets.SelectMany(s => s.Judge.Judgements).Where(j => j.Result != HitResult.Miss).Select(j => j.OffsetNanos!.Value).ToArray();

            if (offsets.Length >= STEADINESS_MIN_HITS && unstableRate(offsets) < MIN_HUMAN_UNSTABLE_RATE)
                flags.Add("too-consistent");

            if (offsets.Length >= GRID_MIN_HITS && gridShare(offsets) >= MAX_GRID_SHARE)
                flags.Add("generated-timing");

            if (run.Sets.Any(overruns))
                flags.Add("taps-after-the-end");

            return flags;
        }

        /// <summary>The most taps in any one-second window.</summary>
        private static int fastestSecond(IReadOnlyList<DrillTap> taps)
        {
            int most = 0;
            for (int start = 0, end = 0; end < taps.Count; end++)
            {
                while (taps[end].TimeNanos - taps[start].TimeNanos >= 1_000_000_000)
                    start++;
                most = Math.Max(most, end - start + 1);
            }

            return most;
        }

        private static double unstableRate(long[] offsets)
        {
            double mean = offsets.Average(o => o / 1e6);
            double variance = offsets.Average(o => (o / 1e6 - mean) * (o / 1e6 - mean));
            return 10 * Math.Sqrt(variance);
        }

        /// <summary>The largest share of offsets with the same sub-millisecond remainder.</summary>
        private static double gridShare(long[] offsets) =>
            offsets.GroupBy(o => ((o % 1_000_000) + 1_000_000) % 1_000_000).Max(g => g.Count()) / (double)offsets.Length;

        private static bool overruns(DrillSetRun set)
        {
            if (set.Judge.Taps.Count == 0)
                return false;

            long end = set.Chart.TimeLimitNanos ?? set.Chart.DurationNanos;
            return set.Judge.Taps[^1].TimeNanos > end + MAX_OVERRUN_NANOS;
        }
    }
}
