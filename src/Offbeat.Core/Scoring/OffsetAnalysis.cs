using System;
using System.Collections.Generic;
using System.Linq;

namespace Offbeat.Core.Scoring
{
    /// <summary>The rules of an offset test, from the plan (§6.1).</summary>
    public sealed record OffsetTestRules
    {
        /// <summary>Taps discarded at the start while the player settles in.</summary>
        public int WarmUpTaps { get; init; } = 8;

        /// <summary>Counted taps needed before the test may stop.</summary>
        public int MinTaps { get; init; } = 48;

        /// <summary>The test stops at this many counted taps however noisy they are.</summary>
        public int MaxTaps { get; init; } = 128;

        /// <summary>Taps further than this many median absolute deviations from the median are outliers.</summary>
        public double OutlierMads { get; init; } = 4;

        /// <summary>The test may stop once the 95% confidence interval of the mean is narrower than ± this.</summary>
        public long TargetHalfWidthNanos { get; init; } = 2_000_000;

        public static readonly OffsetTestRules DEFAULT = new OffsetTestRules();
    }

    /// <summary>The result of analysing an offset test's taps.</summary>
    /// <param name="Kept">Hit errors used for the statistics (outliers removed), in tap order, nanoseconds, positive = late.</param>
    /// <param name="Outliers">Hit errors rejected as outliers.</param>
    /// <param name="Stats">Statistics of <paramref name="Kept"/>.</param>
    /// <param name="ConfidenceHalfWidthNanos">Half-width of the 95% confidence interval of the mean (infinite with fewer than two taps).</param>
    public sealed record OffsetAnalysis(IReadOnlyList<long> Kept, IReadOnlyList<long> Outliers, HitErrorStats Stats, double ConfidenceHalfWidthNanos)
    {
        /// <summary>Two-sided 95% normal quantile. With at least 48 taps the t-distribution's value (≤ 2.01) is within 3%.</summary>
        public const double Z95 = 1.96;

        /// <summary>
        /// Analyses counted hit errors (warm-up already removed): rejects outliers by median absolute deviation, then
        /// computes statistics and the mean's 95% confidence interval.
        /// </summary>
        public static OffsetAnalysis Analyse(IReadOnlyList<long> errors, OffsetTestRules? rules = null)
        {
            ArgumentNullException.ThrowIfNull(errors);
            rules ??= OffsetTestRules.DEFAULT;

            if (errors.Count == 0)
                return new OffsetAnalysis(Array.Empty<long>(), Array.Empty<long>(), default, double.PositiveInfinity);

            double median = Median(errors);
            double mad = medianOf(errors.Select(e => Math.Abs(e - median)).ToArray());

            var kept = new List<long>(errors.Count);
            var outliers = new List<long>();

            foreach (long e in errors)
            {
                // With MAD = 0 (half the taps identical, e.g. synthetic data) nothing is an outlier: no spread to judge by.
                if (mad > 0 && Math.Abs(e - median) > rules.OutlierMads * mad)
                    outliers.Add(e);
                else
                    kept.Add(e);
            }

            var stats = HitErrorStats.From(kept);
            double halfWidth = kept.Count < 2 ? double.PositiveInfinity : Z95 * sampleStandardDeviation(kept, stats.MeanNanos) / Math.Sqrt(kept.Count);

            return new OffsetAnalysis(kept, outliers, stats, halfWidth);
        }

        /// <summary>
        /// Whether a test with these counted taps can stop: at least <see cref="OffsetTestRules.MinTaps"/> and a narrow enough
        /// confidence interval, or <see cref="OffsetTestRules.MaxTaps"/> reached.
        /// </summary>
        public static bool ShouldStop(IReadOnlyList<long> errors, OffsetTestRules? rules = null)
        {
            ArgumentNullException.ThrowIfNull(errors);
            rules ??= OffsetTestRules.DEFAULT;

            if (errors.Count >= rules.MaxTaps)
                return true;
            if (errors.Count < rules.MinTaps)
                return false;

            return Analyse(errors, rules).ConfidenceHalfWidthNanos < rules.TargetHalfWidthNanos;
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
            var sorted = values.OrderBy(v => v).ToArray();
            int mid = sorted.Length / 2;
            return sorted.Length % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2;
        }

        // Sample (n−1) standard deviation for the confidence interval. HitErrorStats reports the population figure, which is
        // what osu!(lazer) uses for unstable rate (HitEventExtensions.CalculateUnstableRate: sqrt(sum of squares / n) × 10).
        private static double sampleStandardDeviation(List<long> values, double mean) =>
            Math.Sqrt(values.Sum(v => (v - mean) * (v - mean)) / (values.Count - 1));
    }
}
