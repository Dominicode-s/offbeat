using System;
using System.Collections.Generic;
using System.Linq;

namespace Offbeat.Core.Scoring
{
    /// <summary>The rules of an offset test, from the plan (§6.1), with the choices the plan left open made explicit.</summary>
    public sealed record OffsetTestRules
    {
        /// <summary>Taps discarded at the start while the player settles in.</summary>
        public int WarmUpTaps { get; init; } = 8;

        /// <summary>Taps used for the offset (after outliers and any settling-in taps are set aside) needed before the test may stop.</summary>
        public int MinTaps { get; init; } = 48;

        /// <summary>
        /// The test stops at this many counted taps (everything after the fixed warm-up, so the test's length is bounded)
        /// however noisy or unsettled they are.
        /// </summary>
        public int MaxTaps { get; init; } = 128;

        /// <summary>
        /// Taps further than this many <em>scaled</em> median absolute deviations (MAD × 1.4826, which estimates the
        /// standard deviation for normally distributed taps) from the median are outliers. 4 ≈ 4 standard deviations:
        /// stray taps go, genuine ones stay. (Raw MAD × 4 would be ~2.7 sd, trimming real taps and biasing the result.)
        /// </summary>
        public double OutlierMads { get; init; } = 4;

        /// <summary>
        /// The outlier cut is never closer to the median than this. For a very consistent player 4 scaled MADs can be ~12 ms,
        /// well inside osu!'s 300 window: without a floor, taps osu! would count would be dropped and UR would read low.
        /// Stray taps (a mis-press, a hesitation) are 100 ms or more off, so they still go.
        /// </summary>
        public long MinOutlierCutNanos { get; init; } = 40_000_000;

        /// <summary>The test may stop once the 95% confidence interval of the mean is narrower than ± this.</summary>
        public long TargetHalfWidthNanos { get; init; } = 2_000_000;

        /// <summary>
        /// Settling in: the first and second halves of the taps used must agree within this many standard errors of their
        /// difference (sd × √(1/n₁ + 1/n₂)), a two-sample check that scales with how consistent the player is. If they don't,
        /// the earliest taps are set aside (an adaptive warm-up) until they do, so a player who took a while to settle isn't
        /// averaged with how they started.
        /// </summary>
        public double SettleZ { get; init; } = 1;

        /// <summary>
        /// Halves within this of each other always count as agreeing (so very consistent players aren't held to sub-ms). 1 standard
        /// error (<see cref="SettleZ"/>) catches settling-in well and costs a steady player about two extra taps on average.
        /// </summary>
        public long MinHalvesToleranceNanos { get; init; } = 1_000_000;

        /// <summary>Granularity of the adaptive warm-up: taps are set aside in steps of this many.</summary>
        public int SettleStep { get; init; } = 4;

        public static readonly OffsetTestRules DEFAULT = new OffsetTestRules();

        /// <exception cref="ArgumentException">The rules contradict each other.</exception>
        public void Validate()
        {
            if (WarmUpTaps < 0 || MinTaps < 4 || MaxTaps < MinTaps || OutlierMads <= 0 || MinOutlierCutNanos < 0 || TargetHalfWidthNanos <= 0
                || SettleZ <= 0 || MinHalvesToleranceNanos < 0 || SettleStep < 1)
                throw new ArgumentException("Inconsistent offset test rules.");
        }
    }

    /// <summary>A counted tap's hit error with its position among the counted taps (for plotting over time).</summary>
    public readonly record struct IndexedError(int Index, long ErrorNanos);

    /// <summary>The result of analysing an offset test's counted taps.</summary>
    /// <param name="Used">Taps the offset comes from, in tap order: not outliers, and after any settling-in taps.</param>
    /// <param name="SettlingIn">Early taps set aside because the player was still settling in.</param>
    /// <param name="Outliers">Taps rejected as outliers (stray taps).</param>
    /// <param name="Stats">
    /// Statistics of <paramref name="Used"/>: the offset, and the unstable rate to show. Stray taps would be misses in osu!,
    /// which osu! leaves out of UR too, so this is comparable with what the player sees in the game.
    /// </param>
    /// <param name="ConfidenceHalfWidthNanos">Half-width of the 95% confidence interval of the mean (infinite with fewer than two).</param>
    /// <param name="HalvesDifferenceNanos">First-half mean minus second-half mean of the taps used (0 with fewer than four).</param>
    /// <param name="ShouldStop">Whether the test has enough data to stop, per the rules.</param>
    /// <param name="Settled">Whether the taps used agree between halves. If the test stopped at the tap cap without settling, say so.</param>
    public sealed record OffsetAnalysis(
        IReadOnlyList<IndexedError> Used,
        IReadOnlyList<IndexedError> SettlingIn,
        IReadOnlyList<IndexedError> Outliers,
        HitErrorStats Stats,
        double ConfidenceHalfWidthNanos,
        double HalvesDifferenceNanos,
        bool ShouldStop,
        bool Settled)
    {
        /// <summary>Normal quantile for a two-sided 95% interval. At 48+ taps the t-distribution's (≤ 2.01) is within 3%.</summary>
        public const double Z95 = 1.96;

        /// <summary>Scales a MAD to a standard deviation estimate for normally distributed data.</summary>
        public const double MAD_TO_SD = 1.4826;

        /// <summary>
        /// Analyses counted hit errors (fixed warm-up already removed), in tap order: rejects stray taps, sets aside
        /// settling-in taps, computes statistics and the mean's 95% confidence interval, and decides whether the test can stop.
        /// </summary>
        public static OffsetAnalysis Analyse(IReadOnlyList<long> errors, OffsetTestRules? rules = null)
        {
            ArgumentNullException.ThrowIfNull(errors);
            rules ??= OffsetTestRules.DEFAULT;
            rules.Validate();

            var none = Array.Empty<IndexedError>();
            if (errors.Count == 0)
                return new OffsetAnalysis(none, none, none, default, double.PositiveInfinity, 0, ShouldStop: false, Settled: false);

            // Stray taps.
            double median = Median(errors);
            double mad = medianOf(errors.Select(e => Math.Abs(e - median)).ToArray());
            double cut = Math.Max(rules.OutlierMads * mad * MAD_TO_SD, rules.MinOutlierCutNanos);

            var kept = new List<IndexedError>(errors.Count);
            var outliers = new List<IndexedError>();

            for (int i = 0; i < errors.Count; i++)
            {
                var tap = new IndexedError(i, errors[i]);
                if (Math.Abs(errors[i] - median) > cut)
                    outliers.Add(tap);
                else
                    kept.Add(tap);
            }

            // Settling in: drop the earliest kept taps, a few at a time, until the halves of what's left agree, while enough
            // taps remain. If no amount does, use everything and report the test unsettled.
            int skip = 0;
            bool settled = false;
            for (int k = 0; kept.Count - k >= Math.Min(rules.MinTaps, kept.Count) && kept.Count - k >= 4; k += rules.SettleStep)
            {
                if (halvesAgree(kept, k, rules))
                {
                    skip = k;
                    settled = true;
                    break;
                }
            }

            var used = kept.Skip(skip).ToList();
            var settlingIn = kept.Take(skip).ToList();
            var usedErrors = used.Select(u => u.ErrorNanos).ToList();

            var stats = HitErrorStats.From(usedErrors);
            double halfWidth = usedErrors.Count < 2 ? double.PositiveInfinity : Z95 * sampleStandardDeviation(usedErrors, stats.MeanNanos) / Math.Sqrt(usedErrors.Count);
            double halves = halvesDifference(kept, skip);

            bool shouldStop = errors.Count >= rules.MaxTaps
                              || (usedErrors.Count >= rules.MinTaps && halfWidth < rules.TargetHalfWidthNanos && settled);

            return new OffsetAnalysis(used, settlingIn, outliers, stats, halfWidth, halves, shouldStop, settled);
        }

        public static double Median(IReadOnlyList<long> values)
        {
            ArgumentNullException.ThrowIfNull(values);
            if (values.Count == 0)
                return double.NaN;

            var sorted = values.OrderBy(v => v).ToArray();
            int mid = sorted.Length / 2;
            return sorted.Length % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + (double)sorted[mid]) / 2;
        }

        /// <summary>Whether the two halves of <paramref name="taps"/> from <paramref name="from"/> on agree, per the rules.</summary>
        private static bool halvesAgree(List<IndexedError> taps, int from, OffsetTestRules rules)
        {
            int count = taps.Count - from;
            if (count < 4)
                return false;

            double mean = 0;
            for (int i = from; i < taps.Count; i++)
                mean += taps[i].ErrorNanos;
            mean /= count;

            double squares = 0;
            for (int i = from; i < taps.Count; i++)
                squares += (taps[i].ErrorNanos - mean) * (taps[i].ErrorNanos - mean);
            double sd = Math.Sqrt(squares / (count - 1));

            int first = count / 2, second = count - first;
            double tolerance = Math.Max(rules.SettleZ * sd * Math.Sqrt(1.0 / first + 1.0 / second), rules.MinHalvesToleranceNanos);
            return Math.Abs(halvesDifference(taps, from)) <= tolerance;
        }

        /// <summary>Mean of the first half minus mean of the second half of <paramref name="taps"/> from <paramref name="from"/> on.</summary>
        private static double halvesDifference(List<IndexedError> taps, int from)
        {
            int count = taps.Count - from;
            if (count < 4)
                return 0;

            int mid = from + count / 2;
            double first = 0, second = 0;
            for (int i = from; i < mid; i++)
                first += taps[i].ErrorNanos;
            for (int i = mid; i < taps.Count; i++)
                second += taps[i].ErrorNanos;

            return first / (mid - from) - second / (taps.Count - mid);
        }

        private static double medianOf(double[] values)
        {
            Array.Sort(values);
            int mid = values.Length / 2;
            return values.Length % 2 == 1 ? values[mid] : (values[mid - 1] + values[mid]) / 2;
        }

        // Sample (n−1) standard deviation for the confidence interval. HitErrorStats reports the population figure, which is
        // what osu!(lazer) uses for unstable rate (HitEventExtensions.CalculateUnstableRate: sqrt(sum of squares / n) × 10).
        private static double sampleStandardDeviation(List<long> values, double mean) =>
            Math.Sqrt(values.Sum(v => (v - mean) * (v - mean)) / (values.Count - 1));
    }
}
