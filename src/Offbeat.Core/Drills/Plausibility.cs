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

        /// <summary>A speed test's rate above this, held over the whole test: past the best human speed tests.</summary>
        public const double MAX_SUSTAINED_TAPS_PER_SECOND = 25;

        /// <summary>
        /// Gaps between taps this even (standard deviation over mean, over at least <see cref="EVENNESS_MIN_GAPS"/> gaps):
        /// people mashing keys are far more uneven (around 0.15–0.4); a script's timer is not.
        /// </summary>
        public const double MIN_HUMAN_GAP_VARIATION = 0.03;

        public const int EVENNESS_MIN_GAPS = 50;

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

        /// <summary>
        /// Two players' runs whose timing goes up and down together this closely (the correlation of their per-note hit
        /// errors, or for speed tests of their gaps between taps) are one run copied, with noise added. Independent players
        /// are near 0; matching one with added noise needs as much noise as the run's own spread to get under this, which
        /// costs a top run its place anyway.
        /// </summary>
        public const double MAX_RESEMBLANCE = 0.6;

        public const int RESEMBLANCE_MIN_PAIRS = 64;

        /// <summary>
        /// How closely <paramref name="a"/>'s timing follows <paramref name="b"/>'s (a correlation, −1 to 1), or null if
        /// there's too little in common to say (different drills' shapes, or under <see cref="RESEMBLANCE_MIN_PAIRS"/> pairs).
        /// </summary>
        public static double? Resemblance(DrillRun a, DrillRun b)
        {
            ArgumentNullException.ThrowIfNull(a);
            ArgumentNullException.ThrowIfNull(b);
            var xs = new List<double>();
            var ys = new List<double>();

            for (int s = 0; s < Math.Min(a.Sets.Count, b.Sets.Count); s++)
            {
                if (a.Spec is SpeedTestDrill)
                {
                    // Gaps between taps, tap by tap.
                    var ta = a.Sets[s].Judge.Taps;
                    var tb = b.Sets[s].Judge.Taps;
                    for (int i = 1; i < Math.Min(ta.Count, tb.Count); i++)
                    {
                        xs.Add(ta[i].TimeNanos - ta[i - 1].TimeNanos);
                        ys.Add(tb[i].TimeNanos - tb[i - 1].TimeNanos);
                    }
                }
                else
                {
                    // Hit errors, note by note, where both hit.
                    var hits = b.Sets[s].Judge.Judgements.Where(j => j.OffsetNanos != null).ToDictionary(j => j.NoteIndex, j => j.OffsetNanos!.Value);
                    foreach (var j in a.Sets[s].Judge.Judgements)
                    {
                        if (j.OffsetNanos is long offset && hits.TryGetValue(j.NoteIndex, out long other))
                        {
                            xs.Add(offset);
                            ys.Add(other);
                        }
                    }
                }
            }

            if (xs.Count < RESEMBLANCE_MIN_PAIRS)
                return null;

            double mx = xs.Average(), my = ys.Average();
            double sxy = 0, sxx = 0, syy = 0;
            for (int i = 0; i < xs.Count; i++)
            {
                sxy += (xs[i] - mx) * (ys[i] - my);
                sxx += (xs[i] - mx) * (xs[i] - mx);
                syy += (ys[i] - my) * (ys[i] - my);
            }

            return sxx == 0 || syy == 0 ? null : sxy / Math.Sqrt(sxx * syy);
        }

        /// <summary>The reasons to flag a run, if any (empty for a plausible one).</summary>
        public static IReadOnlyList<string> Check(DrillRun run)
        {
            ArgumentNullException.ThrowIfNull(run);
            var flags = new List<string>();

            // Chatter (a bouncing switch) isn't a tap: leave it out of the speed checks.
            var taps = run.Sets.Select(s => realTaps(s)).ToArray();

            if (taps.Any(t => fastestSecond(t) > MAX_TAPS_PER_SECOND))
                flags.Add("inhuman-tap-rate");

            if (run.Spec is SpeedTestDrill && run.Sets.Count > 0)
            {
                if (DrillAnalysis.Of(run.Sets[0]).Speed.TapsPerSecond > MAX_SUSTAINED_TAPS_PER_SECOND && !flags.Contains("inhuman-tap-rate"))
                    flags.Add("inhuman-tap-rate");
                if (gapVariation(taps[0]) is double variation && variation < MIN_HUMAN_GAP_VARIATION)
                    flags.Add("too-even");
            }

            var offsets = run.Sets.SelectMany(s => s.Judge.Judgements).Where(j => j.Result != HitResult.Miss).Select(j => j.OffsetNanos!.Value).ToArray();

            if (offsets.Length >= STEADINESS_MIN_HITS && unstableRate(offsets) < MIN_HUMAN_UNSTABLE_RATE)
                flags.Add("too-consistent");

            if (offsets.Length >= GRID_MIN_HITS && gridShare(offsets) >= MAX_GRID_SHARE)
                flags.Add("generated-timing");

            if (run.Sets.Any(overruns))
                flags.Add("taps-after-the-end");

            return flags;
        }

        private static List<DrillTap> realTaps(DrillSetRun set)
        {
            var chatter = new HashSet<int>(DrillAnalysis.Of(set).ChatterTaps);
            return set.Judge.Taps.Where((_, i) => !chatter.Contains(i)).ToList();
        }

        /// <summary>Standard deviation of the gaps between taps over their mean, or null with too few to say.</summary>
        private static double? gapVariation(List<DrillTap> taps)
        {
            if (taps.Count - 1 < EVENNESS_MIN_GAPS)
                return null;

            var gaps = new double[taps.Count - 1];
            for (int i = 1; i < taps.Count; i++)
                gaps[i - 1] = taps[i].TimeNanos - taps[i - 1].TimeNanos;

            double mean = gaps.Average();
            if (mean <= 0)
                return 0;
            return Math.Sqrt(gaps.Average(g => (g - mean) * (g - mean))) / mean;
        }

        /// <summary>The most taps in any one-second window.</summary>
        private static int fastestSecond(List<DrillTap> taps)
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
