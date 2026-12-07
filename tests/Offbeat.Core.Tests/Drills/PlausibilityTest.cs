using System;
using System.Linq;
using NUnit.Framework;
using Offbeat.Core.Drills;

namespace Offbeat.Core.Tests.Drills
{
    [TestFixture]
    public class PlausibilityTest
    {
        private const long ms = 1_000_000;
        private static readonly HitWindows od8 = new HitWindows(8);

        /// <summary>A stream played with errors drawn from a normal-ish spread of <paramref name="sdMs"/>, at real-input resolution.</summary>
        private static DrillRun human(double sdMs, int notes = 256, ulong seed = 1)
        {
            var spec = new StreamDrill { Bpm = 180, Notes = notes, TapStyle = TapStyle.Any };
            var chart = spec.Generate();
            var random = new DrillRandom(seed);
            long last = long.MinValue;

            var taps = chart.Notes.Select(n =>
            {
                // Sum of uniforms ≈ normal; ticks of 100 ns like real timestamps.
                double z = Enumerable.Range(0, 12).Sum(_ => random.NextInt(1_000_000) / 1e6) - 6;
                long t = n.TimeNanos + (long)(z * sdMs * ms) / 100 * 100;
                last = Math.Max(last, t);
                return new DrillTap(last, (TapKey)(n.Index % 2));
            }).ToArray();

            return new DrillRun(spec, 8, new[] { new DrillSetRun(0, chart, DrillJudge.Replay(chart, od8, taps)) }, true);
        }

        [TestCase(5)] // UR ~50: a very good player
        [TestCase(12)]
        [TestCase(25)]
        public void TestHumansPass(double sdMs)
        {
            Assert.That(Plausibility.Check(human(sdMs)), Is.Empty);
        }

        [Test]
        public void TestMachinePerfectIsFlagged()
        {
            Assert.That(Plausibility.Check(human(0.5)), Does.Contain("too-consistent"));
        }

        [Test]
        public void TestShortRunsArentJudgedOnSteadiness()
        {
            Assert.That(Plausibility.Check(human(0.5, notes: 32)), Does.Not.Contain("too-consistent"));
        }

        [Test]
        public void TestGeneratedTimingIsFlagged()
        {
            // Offsets in whole milliseconds, as a script adding round numbers to the note times would produce.
            var spec = new StreamDrill { Bpm = 150, Notes = 128, TapStyle = TapStyle.Any };
            var chart = spec.Generate();
            var random = new DrillRandom(3);
            var taps = chart.Notes.Select(n => new DrillTap(n.TimeNanos - n.TimeNanos % ms + random.NextInt(-8, 8) * ms, TapKey.Primary)).ToArray();
            var run = new DrillRun(spec, 8, new[] { new DrillSetRun(0, chart, DrillJudge.Replay(chart, od8, taps)) }, true);

            Assert.That(Plausibility.Check(run), Does.Contain("generated-timing"));
        }

        [Test]
        public void TestInhumanSpeedIsFlagged()
        {
            var spec = new SpeedTestDrill { Seconds = 10 };
            var chart = spec.Generate();
            // Taps every so often, with a human's ±20% unevenness.
            DrillRun speed(long everyMs)
            {
                var random = new DrillRandom(1);
                long t = 0;
                var taps = Enumerable.Range(0, (int)(10_000 / everyMs) - 1).Select(i =>
                {
                    if (i > 0)
                        t += everyMs * ms + random.NextInt(-(int)everyMs / 5, (int)everyMs / 5) * ms;
                    return new DrillTap(t, (TapKey)(i % 2));
                }).ToArray();
                return new DrillRun(spec, 8, new[] { new DrillSetRun(0, chart, DrillJudge.Replay(chart, od8, taps)) }, true);
            }

            Assert.That(Plausibility.Check(speed(50)), Is.Empty, "20 a second: fast, human");
            Assert.That(Plausibility.Check(speed(25)), Does.Contain("inhuman-tap-rate"), "40 a second");
        }

        [Test]
        public void TestSpeedBotIsFlagged()
        {
            // 290 taps in 10 s, evenly spaced with a little jitter: under 30 in any second, but not a person.
            var spec = new SpeedTestDrill { Seconds = 10 };
            var chart = spec.Generate();
            var random = new DrillRandom(9);
            var taps = Enumerable.Range(0, 290).Select(i => new DrillTap(i * 34_480 * 1000L + (i == 0 ? 0 : random.NextInt(0, 300) * 1000L), (TapKey)(i % 2))).ToArray();
            var run = new DrillRun(spec, 8, new[] { new DrillSetRun(0, chart, DrillJudge.Replay(chart, od8, taps)) }, true);

            var flags = Plausibility.Check(run);
            Assert.That(flags, Does.Contain("inhuman-tap-rate"), "29 a second for 10 s");
            Assert.That(flags, Does.Contain("too-even"));
        }

        [Test]
        public void TestFastHumanSpeedTestPasses()
        {
            // 18 a second, with the unevenness of real mashing.
            var spec = new SpeedTestDrill { Seconds = 10 };
            var chart = spec.Generate();
            var random = new DrillRandom(11);
            long t = 0;
            var taps = Enumerable.Range(0, 180).Select(i =>
            {
                if (i > 0)
                    t += 55_000_000 + random.NextInt(-15_000, 15_000) * 1000L;
                return new DrillTap(t, (TapKey)(i % 2));
            }).ToArray();
            var run = new DrillRun(spec, 8, new[] { new DrillSetRun(0, chart, DrillJudge.Replay(chart, od8, taps)) }, true);

            Assert.That(Plausibility.Check(run), Is.Empty);
        }

        [Test]
        public void TestChatterDoesntCountAsSpeed()
        {
            // 25 real taps in a second, each followed by a 3 ms bounce: 50 presses, but 25 taps.
            var spec = new SpeedTestDrill { Seconds = 1 };
            var chart = spec.Generate();
            var taps = Enumerable.Range(0, 25).SelectMany(i => new[] { new DrillTap(i * 39 * ms, TapKey.Primary), new DrillTap(i * 39 * ms + 3 * ms, TapKey.Primary) });
            var run = new DrillRun(spec, 8, new[] { new DrillSetRun(0, chart, DrillJudge.Replay(chart, od8, taps)) }, true);

            Assert.That(Plausibility.Check(run), Does.Not.Contain("inhuman-tap-rate"));
        }

        [Test]
        public void TestTapsLongAfterTheEnd()
        {
            var spec = new StreamDrill { Bpm = 180, Notes = 16, TapStyle = TapStyle.Any };
            var chart = spec.Generate();
            var taps = chart.Notes.Select(n => new DrillTap(n.TimeNanos, TapKey.Primary)).Append(new DrillTap(chart.DurationNanos + 31_000 * ms, TapKey.Primary));
            var run = new DrillRun(spec, 8, new[] { new DrillSetRun(0, chart, DrillJudge.Replay(chart, od8, taps)) }, true);

            Assert.That(Plausibility.Check(run), Does.Contain("taps-after-the-end"));
        }
    }
}
