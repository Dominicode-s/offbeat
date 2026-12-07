using System;
using System.Diagnostics;

namespace Offbeat.Core.Timing
{
    /// <summary>
    /// Offbeat's single clock domain.
    /// </summary>
    /// <remarks>
    /// Every timestamp in the app (key presses, beat positions, audio callbacks) comes from
    /// <see cref="Now"/>, so they can be compared directly. It is backed by
    /// <see cref="Stopwatch.GetTimestamp"/>, which on Windows is QueryPerformanceCounter (QPC),
    /// the counter WASAPI audio positions are also expressed in.
    /// Raw Input carries no QPC timestamp (<c>GetMessageTime</c> is a coarse millisecond tick count
    /// and must not be converted with this class): stamp input with <see cref="Now"/> the moment the
    /// message is received.
    /// The zero point is arbitrary (system boot on Windows); only differences are meaningful.
    /// </remarks>
    public static class Clock
    {
        private const long nanos_per_second = 1_000_000_000;

        /// <summary>Counter frequency in ticks per second.</summary>
        public static long Frequency => Stopwatch.Frequency;

        /// <summary>The current time in nanoseconds.</summary>
        public static long Now => TicksToNanos(Stopwatch.GetTimestamp(), Stopwatch.Frequency);

        /// <summary>Length of one counter tick, rounded up to whole nanoseconds.</summary>
        public static long ResolutionNanos => (nanos_per_second + Frequency - 1) / Frequency;

        /// <summary>
        /// Converts a raw counter value, from <see cref="Stopwatch.GetTimestamp"/> or a Windows API
        /// that returns raw QPC ticks (e.g. <c>QueryPerformanceCounter</c> itself), to nanoseconds.
        /// </summary>
        /// <remarks>
        /// Do not use this for WASAPI positions such as <c>IAudioClock::GetPosition</c>'s
        /// <c>pu64QPCPosition</c>: those are already converted to 100 ns units.
        /// Use <see cref="HundredNanosToNanos"/> for them. The two only coincide on 10 MHz counters,
        /// so mixing them up passes testing on most PCs and fails on others.
        /// </remarks>
        public static long TicksToNanos(long ticks) => TicksToNanos(ticks, Frequency);

        /// <summary>
        /// Converts a WASAPI QPC position (100 ns units) to nanoseconds on the same scale as <see cref="Now"/>.
        /// </summary>
        public static long HundredNanosToNanos(long hundredNanos) => SaturatingMultiply(hundredNanos, 100);

        /// <summary>
        /// Computes <c>ticks * 1e9 / frequency</c> without intermediate overflow, truncating toward zero.
        /// Results outside the range of <see cref="long"/> saturate to <see cref="long.MinValue"/> or
        /// <see cref="long.MaxValue"/> instead of wrapping or throwing, so one corrupt value from a
        /// driver cannot crash the input or audio thread or produce a time on the wrong side of zero.
        /// </summary>
        internal static long TicksToNanos(long ticks, long frequency)
        {
            if (frequency <= 0)
                throw new ArgumentOutOfRangeException(nameof(frequency), frequency, "Frequency must be positive.");

            // A naive ticks * 1e9 overflows after about 15 minutes of uptime on a 10 MHz counter.
            // Split into whole seconds and a remainder instead. rem * 1e9 cannot overflow while
            // frequency < 9.2 GHz; the 128-bit path covers anything faster.
            if (frequency > long.MaxValue / nanos_per_second)
                return saturate((Int128)ticks * nanos_per_second / frequency);

            long seconds = Math.DivRem(ticks, frequency, out long rem);
            return SaturatingAdd(SaturatingMultiply(seconds, nanos_per_second), rem * nanos_per_second / frequency);
        }

        internal static long SaturatingMultiply(long a, long b)
        {
            long hi = Math.BigMul(a, b, out long lo);
            // No overflow iff the high half is just the sign extension of the low half.
            if (hi == lo >> 63)
                return lo;

            return (a < 0) == (b < 0) ? long.MaxValue : long.MinValue;
        }

        internal static long SaturatingAdd(long a, long b)
        {
            long sum = unchecked(a + b);
            // Overflow iff a and b share a sign and the sum's sign differs.
            if (((a ^ sum) & (b ^ sum)) < 0)
                return a < 0 ? long.MinValue : long.MaxValue;

            return sum;
        }

        private static long saturate(Int128 v)
        {
            if (v > long.MaxValue) return long.MaxValue;
            if (v < long.MinValue) return long.MinValue;

            return (long)v;
        }
    }
}
