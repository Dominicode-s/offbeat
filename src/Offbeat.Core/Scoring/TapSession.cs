using System;
using System.Collections.Generic;

namespace Offbeat.Core.Scoring
{
    /// <summary>
    /// Collects taps against a steady beat: each tap is matched to its nearest beat, the first few are discarded as a
    /// warm-up, and taps more than half a beat from any beat (or a second tap on an already-hit beat) are ignored.
    /// </summary>
    public sealed class TapSession
    {
        private readonly int warmUpTaps;
        private readonly List<long> errors = new List<long>();
        private readonly HashSet<long> hitBeats = new HashSet<long>();
        private int seen;

        /// <param name="warmUpTaps">Taps to discard at the start while the player settles in.</param>
        public TapSession(int warmUpTaps)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(warmUpTaps);
            this.warmUpTaps = warmUpTaps;
        }

        /// <summary>Counted hit errors (tap minus beat, positive = late), in nanoseconds, in tap order.</summary>
        public IReadOnlyList<long> Errors => errors;

        /// <summary>Taps discarded so far as warm-up.</summary>
        public int WarmUpRemaining => Math.Max(0, warmUpTaps - seen);

        public HitErrorStats Stats => HitErrorStats.From(errors);

        /// <summary>Adds a tap matched to its nearest beat.</summary>
        /// <param name="tapTime">When the tap happened.</param>
        /// <param name="beat">Index of the nearest beat.</param>
        /// <param name="beatTime">When that beat sounded.</param>
        /// <param name="beatIntervalNanos">Time between beats.</param>
        /// <returns>The counted error, or null if the tap was discarded.</returns>
        public long? Add(long tapTime, long beat, long beatTime, double beatIntervalNanos)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(beatIntervalNanos);

            long error = tapTime - beatTime;
            if (Math.Abs(error) > beatIntervalNanos / 2)
                return null;

            // A double tap on the same beat is noise, not a second measurement (during the warm-up too: four quick taps on
            // one beat mustn't use up the whole warm-up).
            if (!hitBeats.Add(beat))
                return null;

            if (seen++ < warmUpTaps)
                return null;

            errors.Add(error);
            return error;
        }
    }
}
