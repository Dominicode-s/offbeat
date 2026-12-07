using System;
using System.Collections.Generic;

namespace Offbeat.Core.Scoring
{
    /// <summary>
    /// Counts of hit errors in equal-width bins centred on zero, like osu!'s hit error bar: index 0 is the earliest bin.
    /// Errors beyond the range are counted in the outermost bins so nothing disappears.
    /// </summary>
    public sealed class HitErrorHistogram
    {
        private readonly int[] counts;

        /// <param name="errors">Hit errors in nanoseconds, positive = late.</param>
        /// <param name="binWidthNanos">Width of each bin.</param>
        /// <param name="halfRangeNanos">The histogram covers ± this; must be a whole number of bins.</param>
        public HitErrorHistogram(IEnumerable<long> errors, long binWidthNanos, long halfRangeNanos)
        {
            ArgumentNullException.ThrowIfNull(errors);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(binWidthNanos);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(halfRangeNanos);
            if (halfRangeNanos % binWidthNanos != 0)
                throw new ArgumentException("The range must be a whole number of bins.", nameof(halfRangeNanos));

            BinWidthNanos = binWidthNanos;
            HalfRangeNanos = halfRangeNanos;
            counts = new int[(int)(2 * halfRangeNanos / binWidthNanos)];

            foreach (long e in errors)
            {
                long clamped = Math.Clamp(e, -halfRangeNanos, halfRangeNanos - 1);
                counts[(int)Math.Floor((clamped + (double)halfRangeNanos) / binWidthNanos)]++;
                Total++;
            }
        }

        public long BinWidthNanos { get; }

        public long HalfRangeNanos { get; }

        public int Total { get; }

        public IReadOnlyList<int> Counts => counts;

        /// <summary>The lower edge of bin <paramref name="index"/>, in nanoseconds.</summary>
        public long BinStart(int index) => -HalfRangeNanos + index * BinWidthNanos;
    }
}
