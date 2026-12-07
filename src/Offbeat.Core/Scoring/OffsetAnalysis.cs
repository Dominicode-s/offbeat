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

        /// <summary>Kept taps (after outlier rejection) needed before the test may stop.</summary>
        public int MinTaps { get; init; } = 48;

        /// <summary>
        /// The test stops at this many counted taps (outliers included, so the test's length is bounded) however noisy
        /// or unsettled they are.
        /// </summary>
        public int MaxTaps { get; init; } = 128;

        /// <summary>
        /// Taps further than this many <em>scaled</em> median absolute deviations (MAD × 1.4826, which estimates the
        /// standard deviation for normally distributed taps) from the median are outliers. 4 ≈ 4 standard deviations:
        /// stray taps go, genuine ones stay. (Raw MAD × 4 would be ~2.7 sd, trimming real taps and biasing the result.)
        /// </summary>
        public double OutlierMads { get; init; } = 4;

        /// <summary>
        /// If more than this fraction of taps would be rejected, the MAD isn't describing the data (e.g. two clusters of taps)
        /// and nothing is rejected: outliers are meant to be the odd stray tap.
        /// </summary>
        public double MaxOutlierFraction { get; init; } = 0.2;

        /// <summary>Lower bound for the scaled MAD, so heavily tied data can't make the outlier cut collapse to nothing.</summary>
        public long MinMadNanos { get; init; } = 1_000_000;

        /// <summary>The test may stop once the 95% confidence interval of the mean is narrower than ± this.</summary>
        public long TargetHalfWidthNanos { get; init; } = 2_000_000;

        /// <summary>
        /// The test may only stop early if the means of the first and second halves of the kept taps agree within this:
        /// otherwise the player is still settling and the mean would be biased by the start.
        /// </summary>
        public long MaxHalvesDifferenceNanos { get; init; } = 4_000_000;

        public static readonly OffsetTestRules DEFAULT = new OffsetTestRules();

        /// <exception cref="ArgumentException">The rules contradict each other.</exception>
        public void Validate()
        {
            if (WarmUpTaps < 0 || MinTaps < 2 || MaxTaps < MinTaps || OutlierMads <= 0 || MaxOutlierFraction is < 0 or >= 1 || MinMadNanos <= 0 || TargetHalfWidthNanos <= 0 || MaxHalvesDifferenceNanos <= 0)
                throw new ArgumentException("Inconsistent offset test rules.");
        }
    }

    /// <summary>A counted tap's hit error with its position among the counted taps (for plotting over time).</summary>
    public readonly record struct IndexedError(int Index, long ErrorNanos);

    /// <summary>The result of analysing an offset test's counted taps.</summary>
    /// <param name="Kept">Taps used for the offset (outliers removed), in tap order.</param>
    /// <param name="Outliers">Taps rejected as outliers.</param>
    /// <param name="Stats">Statistics of the kept taps: the offset comes from these.</param>
    /// <param name="AllStats">
    /// Statistics of every counted tap. Its unstable rate is the one to show: osu! doesn't drop any hits when it computes
    /// UR, so this is comparable with what the player sees in the game.
    /// </param>
    /// <param name="ConfidenceHalfWidthNanos">Half-width of the 95% confidence interval of the kept mean (infinite with fewer than two).</param>
    /// <param name="HalvesDifferenceNanos">First-half mean minus second-half mean of the kept taps (0 with fewer than four).</param>
    /// <param name="ShouldStop">Whether the test has enough data to stop, per the rules.</param>
    /// <param name="Settled">Whether the two halves agree: if the test stopped at the tap cap without settling, say so.</param>
    public sealed record OffsetAnalysis(
        IReadOnlyList<IndexedError> Kept,
        IReadOnlyList<IndexedError> Outliers,
        HitErrorStats Stats,
        HitErrorStats AllStats,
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
        /// Analyses counted hit errors (warm-up already removed), in tap order: rejects outliers, computes statistics,
        /// the mean's 95% confidence interval, whether the player has settled, and whether the test can stop.
        /// </summary>
        public static OffsetAnalysis Analyse(IReadOnlyList<long> errors, OffsetTestRules? rules = null)
        {
            ArgumentNullException.ThrowIfNull(errors);
            rules ??= OffsetTestRules.DEFAULT;
            rules.Validate();

            if (errors.Count == 0)
            {
                return new OffsetAnalysis(Array.Empty<IndexedError>(), Array.Empty<IndexedError>(), default, default,
                    double.PositiveInfinity, 0, ShouldStop: false, Settled: false);
            }

            double median = Median(errors);
            double mad = medianOf(errors.Select(e => Math.Abs(e - median)).ToArray());
            double scale = Math.Max(mad * MAD_TO_SD, rules.MinMadNanos);
            double cut = rules.OutlierMads * scale;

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

            if (outliers.Count > rules.MaxOutlierFraction * errors.Count)
            {
                kept = errors.Select((e, i) => new IndexedError(i, e)).ToList();
                outliers.Clear();
            }

            var keptErrors = kept.Select(k => k.ErrorNanos).ToList();
            var stats = HitErrorStats.From(keptErrors);
            double halfWidth = keptErrors.Count < 2 ? double.PositiveInfinity : Z95 * sampleStandardDeviation(keptErrors, stats.MeanNanos) / Math.Sqrt(keptErrors.Count);

            double halves = 0;
            if (keptErrors.Count >= 4)
            {
                int mid = keptErrors.Count / 2;
                halves = keptErrors.Take(mid).Average(e => (double)e) - keptErrors.Skip(mid).Average(e => (double)e);
            }

            bool settled = keptErrors.Count >= 4 && Math.Abs(halves) <= rules.MaxHalvesDifferenceNanos;
            bool shouldStop = errors.Count >= rules.MaxTaps
                              || (keptErrors.Count >= rules.MinTaps && halfWidth < rules.TargetHalfWidthNanos && settled);

            return new OffsetAnalysis(kept, outliers, stats, HitErrorStats.From(errors.ToList()), halfWidth, halves, shouldStop, settled);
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
