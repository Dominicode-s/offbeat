using System;
using System.Diagnostics;
using NUnit.Framework;
using Offbeat.Core.Timing;

namespace Offbeat.Core.Tests.Timing
{
    [TestFixture]
    public class ClockTest
    {
        private const long day = 24L * 60 * 60;

        [TestCase(0L, 10_000_000L, 0L, TestName = "zero")]
        [TestCase(1L, 10_000_000L, 100L, TestName = "one tick at 10 MHz")]
        [TestCase(10_000_000L, 10_000_000L, 1_000_000_000L, TestName = "one second at 10 MHz")]
        // ticks * 1e9 alone overflows here.
        [TestCase(365 * day * 10_000_000, 10_000_000L, 365 * day * 1_000_000_000, TestName = "one year uptime at 10 MHz")]
        [TestCase(365 * day * 3_000_000_000, 3_000_000_000L, 365 * day * 1_000_000_000, TestName = "one year at 3 GHz (TSC)")]
        [TestCase(1L, 3_000_000_000L, 0L, TestName = "sub-nanosecond truncates")]
        [TestCase(24_000_123L, 24_000_000L, 1_000_005_125L, TestName = "24 MHz (ARM64)")]
        [TestCase(3_579_545L, 3_579_545L, 1_000_000_000L, TestName = "3.58 MHz ACPI PM timer")]
        [TestCase(-15_000_000L, 10_000_000L, -1_500_000_000L, TestName = "negative difference")]
        [TestCase(-15_000_001L, 10_000_000L, -1_500_000_100L, TestName = "negative truncates toward zero")]
        public void TestTicksToNanos(long ticks, long frequency, long expected)
        {
            Assert.That(Clock.TicksToNanos(ticks, frequency), Is.EqualTo(expected));
        }

        [TestCase(long.MaxValue, 10_000_000L, long.MaxValue)]
        [TestCase(long.MinValue, 10_000_000L, long.MinValue)]
        [TestCase(1L << 57, 10_000_000L, long.MaxValue)]
        [TestCase(-(1L << 57), 10_000_000L, long.MinValue)]
        [TestCase(long.MaxValue, 1_000_000_000L, long.MaxValue)]
        [TestCase(long.MinValue, 1_000_000_000L, long.MinValue)]
        // Above 1 GHz the result is smaller than the input, so these don't saturate: check the wide path is exact.
        [TestCase(long.MaxValue, 10_000_000_000L, long.MaxValue / 10)]
        [TestCase(long.MinValue, 10_000_000_000L, long.MinValue / 10)]
        public void TestTicksToNanosSaturates(long ticks, long frequency, long expected)
        {
            Assert.That(Clock.TicksToNanos(ticks, frequency), Is.EqualTo(expected));
        }

        // Above ~9.22 GHz a remainder over ~9.22e9 makes rem * 1e9 overflow on the fast path,
        // so these only pass if the 128-bit path is taken.
        [TestCase(19_999_999_999L, 10_000_000_000L, 1_999_999_999L, TestName = "10 GHz, remainder 9.99e9")]
        // 9_223_372_037 * 1e9 is the first remainder product past long.MaxValue.
        [TestCase(9_223_372_037L, 9_223_372_038L, 999_999_999L, TestName = "first overflowing frequency, remainder f-1")]
        [TestCase(-19_999_999_999L, 10_000_000_000L, -1_999_999_999L, TestName = "10 GHz, negative")]
        public void TestTicksToNanosWidePath(long ticks, long frequency, long expected)
        {
            Assert.That(Clock.TicksToNanos(ticks, frequency), Is.EqualTo(expected));
        }

        [Test]
        public void TestTicksToNanosRejectsBadFrequency()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => Clock.TicksToNanos(1, 0));
            Assert.Throws<ArgumentOutOfRangeException>(() => Clock.TicksToNanos(1, -1));
        }

        [TestCase(0L, 0L)]
        [TestCase(1L, 100L)]
        [TestCase(-3L, -300L)]
        [TestCase(long.MaxValue / 100 + 1, long.MaxValue)]
        [TestCase(long.MinValue / 100 - 1, long.MinValue)]
        public void TestHundredNanosToNanos(long input, long expected)
        {
            Assert.That(Clock.HundredNanosToNanos(input), Is.EqualTo(expected));
        }

        [TestCase(long.MaxValue, 1L, long.MaxValue)]
        [TestCase(long.MinValue, -1L, long.MinValue)]
        [TestCase(long.MaxValue, long.MinValue, -1L)]
        [TestCase(5L, -7L, -2L)]
        public void TestSaturatingAdd(long a, long b, long expected)
        {
            Assert.That(Clock.SaturatingAdd(a, b), Is.EqualTo(expected));
        }

        [TestCase(long.MaxValue, 2L, long.MaxValue)]
        [TestCase(long.MinValue, 2L, long.MinValue)]
        [TestCase(long.MinValue, -1L, long.MaxValue)]
        [TestCase(-4L, 5L, -20L)]
        public void TestSaturatingMultiply(long a, long b, long expected)
        {
            Assert.That(Clock.SaturatingMultiply(a, b), Is.EqualTo(expected));
        }

        [Test]
        public void TestNowIsMonotonic()
        {
            long prev = Clock.Now;
            for (int i = 0; i < 1_000_000; i++)
            {
                long now = Clock.Now;
                if (now < prev)
                    Assert.Fail($"Clock went backwards: {prev} then {now}");
                prev = now;
            }
        }

        [Test]
        public void TestNowMatchesStopwatchScale()
        {
            // Compare against Stopwatch over the same span, both being QPC: only conversion errors can differ.
            long a = Clock.Now;
            long ticksA = Stopwatch.GetTimestamp();
            System.Threading.Thread.Sleep(20);
            long ticksB = Stopwatch.GetTimestamp();
            long b = Clock.Now;

            double stopwatchNanos = (ticksB - ticksA) * 1e9 / Stopwatch.Frequency;
            Assert.That(b - a, Is.GreaterThanOrEqualTo((long)stopwatchNanos));
            // The two reads on each side are adjacent, so allow generous slack for preemption only.
            Assert.That(b - a, Is.LessThan(stopwatchNanos + 50_000_000));
        }

        [Test]
        public void TestResolution()
        {
            Assert.That(Clock.ResolutionNanos, Is.InRange(1, 1_000));
        }
    }
}
