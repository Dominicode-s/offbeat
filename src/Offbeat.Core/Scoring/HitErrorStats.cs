using System;
using System.Collections.Generic;
using System.Linq;

namespace Offbeat.Core.Scoring
{
    /// <summary>
    /// Summary statistics of hit errors (tap time minus beat time, positive = late), in nanoseconds.
    /// </summary>
    /// <param name="Count">Number of hits.</param>
    /// <param name="MeanNanos">Average error; the player's (plus hardware's) bias.</param>
    /// <param name="MedianNanos">Middle error; robust to a few stray taps.</param>
    /// <param name="StandardDeviationNanos">Spread (population standard deviation).</param>
    public readonly record struct HitErrorStats(int Count, double MeanNanos, double MedianNanos, double StandardDeviationNanos)
    {
        /// <summary>osu!'s Unstable Rate: the standard deviation in milliseconds, times ten.</summary>
        public double UnstableRate => StandardDeviationNanos / 1e6 * 10;

        public static HitErrorStats From(IReadOnlyCollection<long> errorsNanos)
        {
            ArgumentNullException.ThrowIfNull(errorsNanos);

            if (errorsNanos.Count == 0)
                return default;

            double mean = errorsNanos.Average(e => (double)e);
            double variance = errorsNanos.Sum(e => (e - mean) * (e - mean)) / errorsNanos.Count;

            var sorted = errorsNanos.OrderBy(e => e).ToArray();
            int mid = sorted.Length / 2;
            double median = sorted.Length % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + (double)sorted[mid]) / 2;

            return new HitErrorStats(errorsNanos.Count, mean, median, Math.Sqrt(variance));
        }
    }

    /// <summary>
    /// Compares repeated runs of the same test: if the hardware and the player are consistent, the run means
    /// should agree closely. The plan's check for the timing core: spread of means under ~3 ms.
    /// </summary>
    public static class RunComparison
    {
        /// <summary>Population standard deviation of the run means, in nanoseconds (0 for fewer than two runs).</summary>
        public static double SpreadOfMeansNanos(IReadOnlyCollection<HitErrorStats> runs)
        {
            ArgumentNullException.ThrowIfNull(runs);

            if (runs.Count < 2)
                return 0;

            double mean = runs.Average(r => r.MeanNanos);
            return Math.Sqrt(runs.Sum(r => (r.MeanNanos - mean) * (r.MeanNanos - mean)) / runs.Count);
        }
    }
}
