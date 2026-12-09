using System;
using System.Globalization;

namespace Offbeat.Game.Drills
{
    /// <summary>What the play field shows besides the notes: the count-in, how far through the drill you are, and drift.</summary>
    public static class DrillFeedback
    {
        /// <summary>Recent taps averaged for the drift readout: about two bars of streaming.</summary>
        public const int DRIFT_TAPS = 20;

        /// <summary>Drift within this is "on time": a fraction of osu!'s tightest window, below what a player can correct.</summary>
        public const double ON_TIME_MS = 3;

        /// <summary>The count-in beat to show at chart time <paramref name="nowNanos"/> (4, 3, 2, 1), or null once the notes start.</summary>
        public static int? CountInBeat(long nowNanos, double beatNanos, int countInBeats = DrillPlayer.COUNT_IN_BEATS)
        {
            if (nowNanos >= 0 || beatNanos <= 0)
                return null;

            int beat = (int)Math.Ceiling(-nowNanos / beatNanos);
            return beat > countInBeats ? null : Math.Max(beat, 1);
        }

        /// <summary>How far through a chart of <paramref name="durationNanos"/> chart time <paramref name="nowNanos"/> is, 0 to 1.</summary>
        public static float Progress(long nowNanos, long durationNanos) =>
            durationNanos <= 0 ? 1 : (float)Math.Clamp((double)nowNanos / durationNanos, 0, 1);

        /// <summary>"On time", "4 ms early" or "6 ms late" for a mean hit error; empty with nothing to go on.</summary>
        public static string DescribeDrift(double? meanMs)
        {
            if (meanMs is not double mean || !double.IsFinite(mean))
                return string.Empty;
            if (Math.Abs(mean) < ON_TIME_MS)
                return "On time";

            string ms = Math.Abs(mean).ToString("0", CultureInfo.InvariantCulture);
            return mean < 0 ? $"{ms} ms early" : $"{ms} ms late";
        }
    }

    /// <summary>The mean of the last <see cref="DrillFeedback.DRIFT_TAPS"/> hit errors: where the player is drifting now.</summary>
    public sealed class RecentDrift
    {
        private readonly long[] offsets = new long[DrillFeedback.DRIFT_TAPS];
        private int count, next;
        private long sum;

        public void Add(long offsetNanos)
        {
            if (count == offsets.Length)
                sum -= offsets[next];
            else
                count++;

            offsets[next] = offsetNanos;
            sum += offsetNanos;
            next = (next + 1) % offsets.Length;
        }

        public void Clear()
        {
            count = next = 0;
            sum = 0;
        }

        /// <summary>The mean in milliseconds, or null before any hit.</summary>
        public double? MeanMs => count == 0 ? null : sum / (double)count / 1e6;
    }
}
