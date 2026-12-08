using System;
using System.Collections.Generic;

namespace Offbeat.Core.Scoring
{
    /// <summary>
    /// Counts of hit errors in equal-width bins with one centred on zero, like osu!'s timing distribution: a perfectly
    /// centred player shows one peak, not two bars either side of zero. Index 0 is the earliest bin.
    /// </summary>
    /// <remarks>
    /// Errors beyond the range are counted separately (<see cref="EarlyOverflow"/>, <see cref="LateOverflow"/>) rather
    /// than piled into the edge bins, where they'd look like real taps at the edge.
    /// </remarks>
    public sealed class HitErrorHistogram
    {
        private readonly int[] counts;
        private readonly int centre;

        /// <param name="errors">Hit errors in nanoseconds, positive = late.</param>
        /// <param name="binWidthNanos">Width of each bin.</param>
        /// <param name="bins">Number of bins; must be odd so one is centred on zero.</param>
        public HitErrorHistogram(IEnumerable<long> errors, long binWidthNanos, int bins)
        {
            ArgumentNullException.ThrowIfNull(errors);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(binWidthNanos);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(bins);
            if (bins % 2 == 0)
                throw new ArgumentException("The bin count must be odd so a bin is centred on zero.", nameof(bins));

            BinWidthNanos = binWidthNanos;
            counts = new int[bins];
            centre = bins / 2;

            foreach (long e in errors)
            {
                // Anything beyond the outermost bins overflows anyway; clamping first keeps the arithmetic below in range
                // for any long (Math.Abs(long.MinValue) would throw, and huge values would wrap).
                long limit = (bins / 2 + 1) * binWidthNanos;
                long clamped = Math.Clamp(e, -limit, limit);

                // Round to the nearest bin centre (half-way values away from zero), in exact integer arithmetic.
                long offset = (Math.Abs(clamped) + binWidthNanos / 2) / binWidthNanos * Math.Sign(clamped);
                long index = offset + centre;

                if (index < 0)
                    EarlyOverflow++;
                else if (index >= bins)
                    LateOverflow++;
                else
                    counts[index]++;

                Total++;
            }
        }

        public long BinWidthNanos { get; }

        /// <summary>All errors, including the overflows.</summary>
        public int Total { get; }

        /// <summary>Errors earlier than the first bin.</summary>
        public int EarlyOverflow { get; }

        /// <summary>Errors later than the last bin.</summary>
        public int LateOverflow { get; }

        public IReadOnlyList<int> Counts => counts;

        /// <summary>The centre of bin <paramref name="index"/>, in nanoseconds.</summary>
        public long BinCentre(int index) => (index - centre) * BinWidthNanos;
    }
}
