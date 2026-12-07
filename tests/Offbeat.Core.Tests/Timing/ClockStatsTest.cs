using System;
using System.Diagnostics;
using NUnit.Framework;
using Offbeat.Core.Timing;

namespace Offbeat.Core.Tests.Timing
{
    [TestFixture]
    public class ClockStatsTest
    {
        [Test]
        public void TestSummarise()
        {
            long[] diffs = { 100, 300, 100, 200 };
            var stats = ClockStats.Summarise(diffs, 42.5);

            Assert.Multiple(() =>
            {
                Assert.That(stats.MinStepNanos, Is.EqualTo(100));
                // Sorted 100, 100, 200, 300 → mean of the middle two.
                Assert.That(stats.MedianStepNanos, Is.EqualTo(150));
                Assert.That(stats.CallCostNanos, Is.EqualTo(42.5));
                Assert.That(stats.Steps, Is.EqualTo(4));
                Assert.That(diffs, Is.EqualTo(new long[] { 100, 300, 100, 200 }), "input must not be reordered");
            });
        }

        [Test]
        public void TestSummariseOddCount()
        {
            var stats = ClockStats.Summarise(new long[] { 300, 100, 200 }, 0);
            Assert.That(stats.MedianStepNanos, Is.EqualTo(200));
        }

        [Test]
        public void TestSummariseEmpty()
        {
            var stats = ClockStats.Summarise(ReadOnlySpan<long>.Empty, 1);
            Assert.That(stats, Is.EqualTo(new ClockStats(0, 0, 0, 1, 0)));
        }

        [Test]
        public void TestMeasureStopsAtTimeout()
        {
            var sw = Stopwatch.StartNew();
            var stats = ClockStats.Measure(() => 42, steps: 10, callCostReads: 10, TimeSpan.FromMilliseconds(20));

            Assert.That(sw.Elapsed, Is.LessThan(TimeSpan.FromSeconds(2)));
            Assert.That(stats.Steps, Is.Zero);
        }

        [Test]
        public void TestMeasureWithMaxTimeoutStillCollects()
        {
            long n = 0;
            var stats = ClockStats.Measure(() => n++ / 3, steps: 100, callCostReads: 10, TimeSpan.MaxValue);

            Assert.That(stats.Steps, Is.EqualTo(100));
            Assert.That(stats.MinStepNanos, Is.EqualTo(1));
        }

        [Test]
        public void TestMeasureClock()
        {
            var stats = ClockStats.MeasureClock();
            TestContext.Out.WriteLine($"Clock.Now: resolution {stats.ResolutionNanos} ns, min step {stats.MinStepNanos} ns, "
                                      + $"median step {stats.MedianStepNanos} ns, call cost {stats.CallCostNanos:0.0} ns, steps {stats.Steps}");

            Assert.Multiple(() =>
            {
                Assert.That(stats.Steps, Is.EqualTo(10_000));
                Assert.That(stats.MinStepNanos, Is.InRange(1, 1_000));
                Assert.That(stats.CallCostNanos, Is.InRange(0.1, 10_000));
            });
        }
    }
}
