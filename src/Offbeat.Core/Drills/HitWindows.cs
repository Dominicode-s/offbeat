using System;

namespace Offbeat.Core.Drills
{
    /// <summary>How a hit was judged, as in osu!.</summary>
    public enum HitResult : byte
    {
        Miss,

        /// <summary>A 50.</summary>
        Meh,

        /// <summary>A 100.</summary>
        Ok,

        /// <summary>A 300.</summary>
        Great,
    }

    /// <summary>
    /// osu!standard's hit windows for an overall difficulty (OD), matching osu!lazer: the 300, 100 and 50 windows are
    /// floor(range(OD)) − 0.5 ms either side, and a tap up to 400 ms off the nearest unjudged note is a miss.
    /// </summary>
    public sealed class HitWindows
    {
        public const double MISS_WINDOW_MS = 400;

        public HitWindows(double overallDifficulty)
        {
            if (!double.IsFinite(overallDifficulty) || overallDifficulty < 0 || overallDifficulty > 10)
                throw new ArgumentOutOfRangeException(nameof(overallDifficulty), overallDifficulty, "OD runs from 0 to 10.");

            OverallDifficulty = overallDifficulty;
            GreatNanos = window(overallDifficulty, 80, 50, 20);
            OkNanos = window(overallDifficulty, 140, 100, 60);
            MehNanos = window(overallDifficulty, 200, 150, 100);
        }

        public double OverallDifficulty { get; }

        /// <summary>Half-widths, in nanoseconds.</summary>
        public long GreatNanos { get; }

        public long OkNanos { get; }

        public long MehNanos { get; }

        public static long MissNanos => (long)(MISS_WINDOW_MS * 1e6);

        /// <summary>The result for a tap <paramref name="offsetNanos"/> from its note, or null if it's too far off to count.</summary>
        public HitResult? ResultFor(long offsetNanos)
        {
            long distance = offsetNanos == long.MinValue ? long.MaxValue : Math.Abs(offsetNanos);

            if (distance <= GreatNanos)
                return HitResult.Great;
            if (distance <= OkNanos)
                return HitResult.Ok;
            if (distance <= MehNanos)
                return HitResult.Meh;
            if (distance <= MissNanos)
                return HitResult.Miss;

            return null;
        }

        /// <summary>Whether a note can still be hit <paramref name="offsetNanos"/> after it (false once its 50 window has passed).</summary>
        public bool CanBeHit(long offsetNanos) => offsetNanos <= MehNanos;

        // osu!'s DifficultyRange: linear from OD 0 to 5 and from 5 to 10. Whole milliseconds less a half, in nanoseconds.
        private static long window(double od, double at0, double at5, double at10)
        {
            double ms = od > 5 ? at5 + (at10 - at5) * (od - 5) / 5
                : od < 5 ? at5 + (at5 - at0) * (od - 5) / 5
                : at5;

            return (long)(Math.Floor(ms) * 1_000_000) - 500_000;
        }
    }
}
