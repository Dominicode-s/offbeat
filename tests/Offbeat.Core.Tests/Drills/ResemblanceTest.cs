using System;
using System.Linq;
using NUnit.Framework;
using Offbeat.Core.Drills;

namespace Offbeat.Core.Tests.Drills
{
    [TestFixture]
    public class ResemblanceTest
    {
        private const long ms = 1_000_000;
        private static readonly StreamDrill spec = new StreamDrill { Bpm = 180, Notes = 256, Seed = 3 };

        private static double gaussian(Random random) => Math.Sqrt(-2 * Math.Log(1 - random.NextDouble())) * Math.Cos(2 * Math.PI * random.NextDouble());

        /// <summary>A run with these per-note errors (ms).</summary>
        private static DrillRun run(double[] errorsMs)
        {
            var chart = spec.Generate();
            var taps = chart.Notes.Select(n => new DrillTap(n.TimeNanos + (long)(errorsMs[n.Index] * ms), (TapKey)(n.Index % 2)));
            return new DrillRun(spec, 8, new[] { new DrillSetRun(0, chart, DrillJudge.Replay(chart, new HitWindows(8), taps)) }, true);
        }

        private static double[] player(int seed, double sdMs)
        {
            var random = new Random(seed);
            return Enumerable.Range(0, 256).Select(_ => sdMs * gaussian(random)).ToArray();
        }

        [Test]
        public void TestIndependentPlayersDontResemble()
        {
            for (int seed = 1; seed <= 20; seed++)
            {
                double r = Plausibility.Resemblance(run(player(seed, 7)), run(player(seed + 100, 7)))!.Value;
                Assert.That(Math.Abs(r), Is.LessThan(Plausibility.MAX_RESEMBLANCE / 2), $"seed {seed}");
            }
        }

        [Test]
        public void TestACopyWithNoiseResembles()
        {
            var original = player(1, 6);
            var noise = player(2, 4); // noise of two thirds the run's own spread
            var copy = original.Select((e, i) => e + noise[i] + 15).ToArray(); // shifted later, too

            Assert.That(Plausibility.Resemblance(run(copy), run(original)), Is.GreaterThan(Plausibility.MAX_RESEMBLANCE));
        }

        [Test]
        public void TestSpeedTestsCompareGaps()
        {
            var speed = new SpeedTestDrill { Taps = 200 };
            var chart = speed.Generate();
            DrillRun tapped(Func<int, long> gap)
            {
                long t = 0;
                var taps = Enumerable.Range(0, 200).Select(i => new DrillTap(t += gap(i), (TapKey)(i % 2))).ToList();
                return new DrillRun(speed, 8, new[] { new DrillSetRun(0, chart, DrillJudge.Replay(chart, new HitWindows(8), taps)) }, true);
            }

            var ra = new Random(1);
            var rb = new Random(2);
            var a = Enumerable.Range(0, 200).Select(_ => (long)(70 * ms + 8 * ms * gaussian(ra))).ToArray();
            var b = Enumerable.Range(0, 200).Select(_ => (long)(70 * ms + 8 * ms * gaussian(rb))).ToArray();

            Assert.That(Plausibility.Resemblance(tapped(i => a[i]), tapped(i => a[i] + 100_000))!.Value, Is.GreaterThan(0.99));
            Assert.That(Math.Abs(Plausibility.Resemblance(tapped(i => a[i]), tapped(i => b[i]))!.Value), Is.LessThan(0.3));
        }

        [Test]
        public void TestTooLittleInCommon()
        {
            var shortSpec = new StreamDrill { Bpm = 180, Notes = 32 };
            var chart = shortSpec.Generate();
            var r = new DrillRun(shortSpec, 8, new[] { new DrillSetRun(0, chart, DrillJudge.Replay(chart, new HitWindows(8), chart.Notes.Select(n => new DrillTap(n.TimeNanos, (TapKey)(n.Index % 2))))) }, true);
            Assert.That(Plausibility.Resemblance(r, r), Is.Null);
        }
    }
}
