using System;
using NUnit.Framework;
using Offbeat.Core.Scoring;

namespace Offbeat.Core.Tests.Scoring
{
    [TestFixture]
    public class HitErrorStatsTest
    {
        private const long ms = 1_000_000;

        [Test]
        public void TestStats()
        {
            var stats = HitErrorStats.From(new[] { -10 * ms, 0, 10 * ms, 20 * ms });

            Assert.Multiple(() =>
            {
                Assert.That(stats.Count, Is.EqualTo(4));
                Assert.That(stats.MeanNanos, Is.EqualTo(5 * ms));
                Assert.That(stats.MedianNanos, Is.EqualTo(5 * ms));
                Assert.That(stats.StandardDeviationNanos, Is.EqualTo(Math.Sqrt(125) * ms).Within(1));
                Assert.That(stats.UnstableRate, Is.EqualTo(Math.Sqrt(125) * 10).Within(1e-6), "UR is sd in ms × 10");
            });
        }

        [Test]
        public void TestOddMedian()
        {
            Assert.That(HitErrorStats.From(new[] { 30 * ms, -5 * ms, 1 * ms }).MedianNanos, Is.EqualTo(1 * ms));
        }

        [Test]
        public void TestEmpty()
        {
            Assert.That(HitErrorStats.From(Array.Empty<long>()), Is.EqualTo(default(HitErrorStats)));
        }

        [Test]
        public void TestSpreadOfMeans()
        {
            var runs = new[]
            {
                new HitErrorStats(60, 10 * ms, 0, 0),
                new HitErrorStats(60, 12 * ms, 0, 0),
                new HitErrorStats(60, 14 * ms, 0, 0),
            };

            Assert.That(RunComparison.RangeOfMeansNanos(runs), Is.EqualTo(4 * ms));
            Assert.That(RunComparison.SampleSdOfMeansNanos(runs), Is.EqualTo(2 * ms).Within(1));
            Assert.That(RunComparison.RangeOfMeansNanos(runs[..1]), Is.Zero);
            Assert.That(RunComparison.SampleSdOfMeansNanos(runs[..1]), Is.Zero);
        }
    }
}
