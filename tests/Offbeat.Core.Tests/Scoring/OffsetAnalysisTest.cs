using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using NUnit.Framework;
using Offbeat.Core.Scoring;

namespace Offbeat.Core.Tests.Scoring
{
    [TestFixture]
    public class OffsetAnalysisTest
    {
        private const long ms = 1_000_000;

        [Test]
        public void TestOutliersByMedianAbsoluteDeviation()
        {
            // Median 0, MAD 10 ms: anything more than 40 ms from the median goes.
            long[] errors = { -10 * ms, -10 * ms, 0, 0, 0, 10 * ms, 10 * ms, 41 * ms, -60 * ms };
            var analysis = OffsetAnalysis.Analyse(errors);

            Assert.That(analysis.Outliers, Is.EquivalentTo(new[] { 41 * ms, -60 * ms }));
            Assert.That(analysis.Kept, Has.Count.EqualTo(7));
            Assert.That(analysis.Stats.MeanNanos, Is.Zero);
        }

        [Test]
        public void TestBoundaryIsKept()
        {
            long[] errors = { -10 * ms, -10 * ms, 0, 0, 0, 10 * ms, 10 * ms, 40 * ms };
            Assert.That(OffsetAnalysis.Analyse(errors).Outliers, Is.Empty, "exactly 4 MAD away is kept");
        }

        [Test]
        public void TestZeroSpreadKeepsEverything()
        {
            long[] errors = { 5 * ms, 5 * ms, 5 * ms, 5 * ms, 90 * ms };
            var analysis = OffsetAnalysis.Analyse(errors);

            Assert.That(analysis.Outliers, Is.Empty, "MAD 0 gives no scale to reject by");
        }

        [Test]
        public void TestConfidenceIntervalUsesSampleSd()
        {
            long[] errors = { -2 * ms, 0, 2 * ms, 0 };
            var analysis = OffsetAnalysis.Analyse(errors);

            double sampleSd = Math.Sqrt(8.0 / 3) * ms;
            Assert.That(analysis.ConfidenceHalfWidthNanos, Is.EqualTo(OffsetAnalysis.Z95 * sampleSd / 2).Within(1));
            Assert.That(analysis.Stats.StandardDeviationNanos, Is.EqualTo(Math.Sqrt(2.0) * ms).Within(1), "reported sd is the population figure (osu!'s UR)");
        }

        [Test]
        public void TestEmptyAndSingle()
        {
            Assert.That(OffsetAnalysis.Analyse(Array.Empty<long>()).ConfidenceHalfWidthNanos, Is.EqualTo(double.PositiveInfinity));
            Assert.That(OffsetAnalysis.Analyse(new[] { 3 * ms }).ConfidenceHalfWidthNanos, Is.EqualTo(double.PositiveInfinity));
        }

        [Test]
        public void TestStoppingRule()
        {
            var rules = OffsetTestRules.DEFAULT;

            // A very consistent player: narrow interval, but still needs the minimum number of taps.
            long[] tight = Enumerable.Range(0, rules.MinTaps - 1).Select(i => (long)((i % 3 - 1) * ms)).ToArray();
            Assert.That(OffsetAnalysis.ShouldStop(tight), Is.False, "below the minimum");
            Assert.That(OffsetAnalysis.ShouldStop(tight.Append(0).ToArray()), Is.True, "minimum reached and interval narrow");

            // A noisy player: ±40 ms alternating keeps the interval wide until the cap.
            long[] noisy = Enumerable.Range(0, rules.MaxTaps - 1).Select(i => (i % 2 == 0 ? 40 : -40) * ms).ToArray();
            Assert.That(OffsetAnalysis.ShouldStop(noisy), Is.False, "interval still wide");
            Assert.That(OffsetAnalysis.ShouldStop(noisy.Append(40 * ms).ToArray()), Is.True, "maximum reached");
        }

        [TestCase("steady-late")]
        [TestCase("noisy-early")]
        public void TestGoldenLogs(string name)
        {
            string dir = Path.Combine(TestContext.CurrentContext.TestDirectory, "TestData", "Offset");
            long[] errors = File.ReadAllLines(Path.Combine(dir, name + ".csv"))
                                .Where(l => l.Length > 0 && !l.StartsWith('#'))
                                .Select(long.Parse)
                                .ToArray();

            using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, name + ".expected.json")));
            var expected = json.RootElement;

            var analysis = OffsetAnalysis.Analyse(errors);

            Assert.Multiple(() =>
            {
                Assert.That(analysis.Kept, Has.Count.EqualTo(expected.GetProperty("count").GetInt32()));
                Assert.That(analysis.Outliers, Has.Count.EqualTo(expected.GetProperty("outliers").GetInt32()));
                Assert.That(analysis.Stats.MeanNanos, Is.EqualTo(expected.GetProperty("meanNanos").GetDouble()).Within(1));
                Assert.That(analysis.Stats.MedianNanos, Is.EqualTo(expected.GetProperty("medianNanos").GetDouble()).Within(1));
                Assert.That(analysis.Stats.StandardDeviationNanos, Is.EqualTo(expected.GetProperty("populationSdNanos").GetDouble()).Within(1));
                Assert.That(analysis.Stats.UnstableRate, Is.EqualTo(expected.GetProperty("unstableRate").GetDouble()).Within(1e-5));
                Assert.That(analysis.ConfidenceHalfWidthNanos, Is.EqualTo(expected.GetProperty("halfWidthNanos").GetDouble()).Within(1));
            });
        }

        [Test]
        public void TestHistogram()
        {
            long[] errors = { -50 * ms, -9 * ms, -1, 0, 4 * ms, 5 * ms, 99 * ms };
            var histogram = new HitErrorHistogram(errors, binWidthNanos: 5 * ms, halfRangeNanos: 20 * ms);

            Assert.That(histogram.Counts, Has.Count.EqualTo(8));
            Assert.That(histogram.Total, Is.EqualTo(7));
            Assert.That(histogram.Counts, Is.EqualTo(new[] { 1, 0, 1, 1, 2, 1, 0, 1 }), "outermost bins collect out-of-range errors");
            Assert.That(histogram.BinStart(4), Is.Zero);
        }

        [Test]
        public void TestHistogramRangeMustBeWholeBins()
        {
            Assert.Throws<ArgumentException>(() => _ = new HitErrorHistogram(Array.Empty<long>(), 3 * ms, 10 * ms));
        }
    }
}
