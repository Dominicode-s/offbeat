using System;
using System.Globalization;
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

        private static long[] errorsOf(OffsetAnalysis a, bool kept) => (kept ? a.Used : a.Outliers).Select(e => e.ErrorNanos).ToArray();

        [Test]
        public void TestOutliersByScaledMedianAbsoluteDeviation()
        {
            // Median 0, raw MAD 10 ms → scaled 14.826 ms → cut at 59.3 ms.
            long[] errors = { -10 * ms, -10 * ms, 0, 0, 0, 10 * ms, 10 * ms, 59 * ms, -60 * ms };
            var analysis = OffsetAnalysis.Analyse(errors);

            Assert.That(errorsOf(analysis, kept: false), Is.EqualTo(new[] { -60 * ms }));
            Assert.That(analysis.Used, Has.Count.EqualTo(8), "59 ms is inside the cut");
            Assert.That(analysis.Outliers.Single().Index, Is.EqualTo(8), "outliers keep their position in the tap order");
        }

        [Test]
        public void TestGenuineTapsOfANormalPlayerAreKept()
        {
            // 2.7 sd away: raw MAD × 4 would drop this; scaled MAD × 4 (≈ 4 sd) keeps it.
            var random = new Random(5);
            long[] errors = Enumerable.Range(0, 200).Select(_ => (long)(normal(random) * 10 * ms)).Append(27 * ms).ToArray();

            Assert.That(OffsetAnalysis.Analyse(errors).Outliers.Select(o => o.ErrorNanos), Does.Not.Contain(27 * ms));
        }

        [Test]
        public void TestConsistentPlayersSloppyTapIsKept()
        {
            // sd ~3 ms: 4 scaled MADs is ~12 ms, but a 15 ms tap is a 300 in osu! and must count towards UR.
            var random = new Random(21);
            long[] errors = Enumerable.Range(0, 100).Select(_ => (long)(normal(random) * 3 * ms)).Append(15 * ms).Append(-150 * ms).ToArray();
            var analysis = OffsetAnalysis.Analyse(errors);

            Assert.That(analysis.Outliers.Select(o => o.ErrorNanos), Is.EqualTo(new[] { -150 * ms }), "only the real stray goes");
        }

        [Test]
        public void TestTiedDataStillRejectsStrays()
        {
            // More than half the taps identical: MAD is 0, but the 1 ms floor still gives a sensible cut.
            long[] errors = Enumerable.Repeat(5 * ms, 10).Concat(new[] { 6 * ms, 3 * ms, 90 * ms }).ToArray();
            var analysis = OffsetAnalysis.Analyse(errors);

            Assert.That(errorsOf(analysis, kept: false), Is.EqualTo(new[] { 90 * ms }));
            Assert.That(analysis.Used, Has.Count.EqualTo(12), "taps within a few ms are not rejected");
        }

        [Test]
        public void TestStrayTapsDontInflateUnstableRate()
        {
            // A stray tap 200 ms off would be a miss in osu!, which osu! leaves out of UR too.
            long[] steady = { -10 * ms, -10 * ms, 0, 0, 0, 10 * ms, 10 * ms };
            long[] withStray = steady.Append(-200 * ms).ToArray();

            Assert.That(OffsetAnalysis.Analyse(withStray).Outliers, Has.Count.EqualTo(1));
            Assert.That(OffsetAnalysis.Analyse(withStray).Stats.UnstableRate, Is.EqualTo(OffsetAnalysis.Analyse(steady).Stats.UnstableRate));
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
        public void TestEmpty()
        {
            var analysis = OffsetAnalysis.Analyse(Array.Empty<long>());
            Assert.That(analysis.ConfidenceHalfWidthNanos, Is.EqualTo(double.PositiveInfinity));
            Assert.That(analysis.Stats.Count, Is.Zero, "callers check the count before showing a mean");
            Assert.That(analysis.ShouldStop, Is.False);
        }

        [Test]
        public void TestStoppingRuleCountsKeptTapsForTheMinimum()
        {
            var rules = OffsetTestRules.DEFAULT;

            // A very consistent player, with three strays: 47 kept taps isn't enough even though 50 were counted.
            long[] tight = Enumerable.Range(0, rules.MinTaps - 1).Select(i => (long)((i % 3 - 1) * ms)).ToArray();
            long[] withStrays = tight.Concat(new[] { 300 * ms, -300 * ms, 250 * ms }).ToArray();
            Assert.That(OffsetAnalysis.Analyse(withStrays).ShouldStop, Is.False, "47 kept taps");
            Assert.That(OffsetAnalysis.Analyse(withStrays.Append(0).ToArray()).ShouldStop, Is.True, "48 kept taps, narrow interval");
        }

        [Test]
        public void TestStoppingRuleCapCountsAllTaps()
        {
            var rules = OffsetTestRules.DEFAULT;
            var random = new Random(9);
            long[] noisy = Enumerable.Range(0, rules.MaxTaps - 1).Select(_ => (long)(normal(random) * 40 * ms)).ToArray();

            Assert.That(OffsetAnalysis.Analyse(noisy).ShouldStop, Is.False, "interval still wide");
            Assert.That(OffsetAnalysis.Analyse(noisy.Append(40 * ms).ToArray()).ShouldStop, Is.True, "cap reached");
        }

        [Test]
        public void TestUnsettledPlayerDoesNotStopEarly()
        {
            // Settling in: the first half averages +10 ms, the second 0, with little spread. The interval alone would allow
            // a stop at 48 taps with a biased mean.
            long[] drifting = Enumerable.Range(0, 60).Select(i => (i < 30 ? 10 : 0) * ms + (i % 2) * ms).ToArray();
            var analysis = OffsetAnalysis.Analyse(drifting);

            Assert.That(analysis.ConfidenceHalfWidthNanos, Is.LessThan(2 * ms));
            Assert.That(analysis.Settled, Is.False);
            Assert.That(analysis.ShouldStop, Is.False);
            Assert.That(analysis.HalvesDifferenceNanos, Is.GreaterThan(4 * ms), "still unsettled after setting aside what it can");
        }

        [Test]
        public void TestTwoClustersAreNotTreatedAsOutliers()
        {
            // Taps alternating ±40 ms: MAD is 40 ms, so the scaled cut (~237 ms) keeps both clusters.
            long[] errors = Enumerable.Range(0, 60).Select(i => (i % 2 == 0 ? 40 : -40) * ms).ToArray();
            var analysis = OffsetAnalysis.Analyse(errors);

            Assert.That(analysis.Outliers, Is.Empty);
            Assert.That(analysis.Stats.MeanNanos, Is.Zero);
        }

        [Test]
        public void TestSettlingInIsSetAside()
        {
            // The first 12 taps at +10 ms while settling, then steady at 0 ms ± 4: the offset must come from the steady part.
            // (With little jitter the settling taps would be outliers instead, with the same effect on the mean.)
            long[] errors = Enumerable.Range(0, 80).Select(i => (i < 12 ? 10 : 0) * ms + (i % 5 - 2) * 2 * ms).ToArray();
            var analysis = OffsetAnalysis.Analyse(errors);

            double untrimmedBias = errors.Average(e => (double)e); // 1.5 ms

            Assert.That(analysis.Outliers, Is.Empty);
            Assert.That(analysis.Settled, Is.True);
            Assert.That(analysis.SettlingIn, Is.Not.Empty, "early taps set aside");
            Assert.That(analysis.Stats.MeanNanos, Is.LessThan(untrimmedBias), "less biased than averaging everything");
            // What remains is below what a two-sample check can detect at this jitter: about a millisecond.
            Assert.That(analysis.Stats.MeanNanos, Is.EqualTo(0).Within(1.2 * ms));
            Assert.That(analysis.ShouldStop, Is.True);
        }

        [Test]
        public void TestStationaryPlayerKeepsEveryTap()
        {
            var random = new Random(17);
            long[] errors = Enumerable.Range(0, 100).Select(_ => (long)(normal(random) * 8 * ms)).ToArray();
            var analysis = OffsetAnalysis.Analyse(errors);

            Assert.That(analysis.Settled, Is.True);
            Assert.That(analysis.SettlingIn, Is.Empty);
        }

        [Test]
        public void TestRulesAreValidated()
        {
            Assert.Throws<ArgumentException>(() => OffsetAnalysis.Analyse(new[] { 0L }, new OffsetTestRules { MinTaps = 200 }));
            Assert.Throws<ArgumentException>(() => OffsetAnalysis.Analyse(new[] { 0L }, new OffsetTestRules { OutlierMads = 0 }));
        }

        [TestCase("steady-late")]
        [TestCase("noisy-early")]
        [TestCase("heavy-tails")]
        [TestCase("settling-in")]
        public void TestGoldenLogs(string name)
        {
            string dir = Path.Combine(TestContext.CurrentContext.TestDirectory, "TestData", "Offset");
            long[] errors = File.ReadAllLines(Path.Combine(dir, name + ".csv"))
                                .Select(l => l.Trim())
                                .Where(l => l.Length > 0 && !l.StartsWith('#'))
                                .Select(l => long.Parse(l, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture))
                                .ToArray();

            using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, name + ".expected.json")));
            var expected = json.RootElement;

            var analysis = OffsetAnalysis.Analyse(errors);

            Assert.Multiple(() =>
            {
                Assert.That(analysis.Used, Has.Count.EqualTo(expected.GetProperty("count").GetInt32()));
                Assert.That(analysis.SettlingIn, Has.Count.EqualTo(expected.GetProperty("settlingIn").GetInt32()));
                Assert.That(analysis.Outliers, Has.Count.EqualTo(expected.GetProperty("outliers").GetInt32()));
                Assert.That(analysis.Stats.MeanNanos, Is.EqualTo(expected.GetProperty("meanNanos").GetDouble()).Within(1));
                Assert.That(analysis.Stats.MedianNanos, Is.EqualTo(expected.GetProperty("medianNanos").GetDouble()).Within(1));
                Assert.That(analysis.Stats.StandardDeviationNanos, Is.EqualTo(expected.GetProperty("populationSdNanos").GetDouble()).Within(1));
                Assert.That(analysis.Stats.UnstableRate, Is.EqualTo(expected.GetProperty("unstableRate").GetDouble()).Within(1e-5));
                Assert.That(analysis.ConfidenceHalfWidthNanos, Is.EqualTo(expected.GetProperty("halfWidthNanos").GetDouble()).Within(1));
                Assert.That(analysis.Settled, Is.EqualTo(expected.GetProperty("settled").GetBoolean()));
            });

            // The stopping rule, replayed tap by tap as the test would run.
            var stopAt = expected.GetProperty("stopAtCount");
            int? expectedStop = stopAt.ValueKind == JsonValueKind.Null ? null : stopAt.GetInt32();
            int? actualStop = null;
            for (int c = 2; c <= errors.Length && actualStop == null; c++)
            {
                if (OffsetAnalysis.Analyse(errors[..c]).ShouldStop)
                    actualStop = c;
            }

            Assert.That(actualStop, Is.EqualTo(expectedStop), "stops at the same tap");
        }

        [Test]
        public void TestHistogramCentresABinOnZero()
        {
            long[] errors = { -2 * ms, 0, 2 * ms, 3 * ms, -3 * ms, 7 * ms, -8 * ms, 40 * ms, -99 * ms };
            var histogram = new HitErrorHistogram(errors, binWidthNanos: 5 * ms, bins: 5);

            // Bins centred on -10, -5, 0, 5, 10 ms; half-way values round away from zero.
            Assert.That(histogram.Counts, Is.EqualTo(new[] { 1, 1, 3, 2, 0 }));
            Assert.That(histogram.EarlyOverflow, Is.EqualTo(1));
            Assert.That(histogram.LateOverflow, Is.EqualTo(1));
            Assert.That(histogram.Total, Is.EqualTo(errors.Length));
            Assert.That(histogram.BinCentre(2), Is.Zero);
            Assert.That(histogram.BinCentre(0), Is.EqualTo(-10 * ms));
        }

        [Test]
        public void TestHistogramHandlesExtremeValues()
        {
            var histogram = new HitErrorHistogram(new[] { long.MinValue, long.MaxValue, long.MaxValue - 1 }, ms, 5);
            Assert.That(histogram.EarlyOverflow, Is.EqualTo(1));
            Assert.That(histogram.LateOverflow, Is.EqualTo(2));
        }

        [Test]
        public void TestHistogramNeedsOddBins()
        {
            Assert.Throws<ArgumentException>(() => _ = new HitErrorHistogram(Array.Empty<long>(), ms, 4));
        }

        private static double normal(Random random) =>
            Math.Sqrt(-2 * Math.Log(1 - random.NextDouble())) * Math.Sin(2 * Math.PI * random.NextDouble());
    }
}
