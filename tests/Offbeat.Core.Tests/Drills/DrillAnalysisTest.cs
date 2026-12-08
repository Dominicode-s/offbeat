using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Offbeat.Core.Drills;

namespace Offbeat.Core.Tests.Drills
{
    [TestFixture]
    public class DrillAnalysisTest
    {
        private const long ms = 1_000_000;
        private static readonly HitWindows od8 = new HitWindows(8);

        private static DrillAnalysis play(DrillChart chart, IEnumerable<DrillTap> taps) =>
            DrillAnalysis.Of(new DrillSetRun(0, chart, DrillJudge.Replay(chart, od8, taps)));

        private static DrillChart stream(int notes, double bpm = 120) => new StreamDrill { Bpm = bpm, Notes = notes, TapStyle = TapStyle.Any }.Generate();

        [Test]
        public void TestEarlyLateSplit()
        {
            // 120 BPM: notes 125 ms apart. Errors: −10, +20, −4, +6, 0.
            long[] errors = { -10, 20, -4, 6, 0 };
            var chart = stream(5);
            var analysis = play(chart, chart.Notes.Select((n, i) => new DrillTap(n.TimeNanos + errors[i] * ms, TapKey.Primary)));

            Assert.That(analysis.EarlyHits, Is.EqualTo(2));
            Assert.That(analysis.LateHits, Is.EqualTo(2), "exactly on time is neither");
            Assert.That(analysis.EarlyMeanMs, Is.EqualTo(-7));
            Assert.That(analysis.LateMeanMs, Is.EqualTo(13));
        }

        [Test]
        public void TestErrorOverTimeShowsFatigue()
        {
            // 128 notes: steady for the first half, then wobbling ±20 ms.
            var chart = stream(128, bpm: 150);
            var analysis = play(chart, chart.Notes.Select((n, i) =>
                new DrillTap(n.TimeNanos + (i < 64 ? 0 : (i % 2 == 0 ? 20 : -20)) * ms, TapKey.Primary)));

            Assert.That(analysis.OverTime, Has.Count.EqualTo(16), "128 notes in windows of 8");
            Assert.That(analysis.OverTime.All(w => w.Notes == 8));
            Assert.That(analysis.OverTime[0].UnstableRate, Is.Zero);
            Assert.That(analysis.OverTime[15].UnstableRate, Is.EqualTo(200).Within(1e-9));
            Assert.That(analysis.OverTime[15].StartNanos, Is.EqualTo(chart.Notes[120].TimeNanos));
            Assert.That(analysis.UnstableRateDrift, Is.EqualTo(200).Within(1e-9));
        }

        [Test]
        public void TestWindowsCoverEveryNoteOnce()
        {
            var chart = stream(31);
            var analysis = play(chart, chart.Notes.Select(n => new DrillTap(n.TimeNanos, TapKey.Primary)));

            Assert.That(analysis.OverTime.Sum(w => w.Notes), Is.EqualTo(31));
            Assert.That(analysis.OverTime.Select(w => w.Notes), Is.EqualTo(new[] { 10, 10, 11 }), "split evenly: no short leftover");
            Assert.That(analysis.OverTime.Select(w => w.FirstNote), Is.EqualTo(new[] { 0, 10, 20 }));
            Assert.That(analysis.UnstableRateDrift, Is.Null, "quarters of 7 hits: too few to say");
        }

        [Test]
        public void TestMissesStayOutOfTheTimingButCountInWindows()
        {
            var chart = stream(16);
            var analysis = play(chart, chart.Notes.Where((n, i) => i >= 8).Select(n => new DrillTap(n.TimeNanos + 5 * ms, TapKey.Primary)));

            Assert.That(analysis.OverTime[0].Hits, Is.Zero);
            Assert.That(analysis.OverTime[0].MeanErrorMs, Is.Zero);
            Assert.That(analysis.OverTime[1].Hits, Is.EqualTo(8));
            Assert.That(analysis.OverTime[1].MeanErrorMs, Is.EqualTo(5));
        }

        [Test]
        public void TestKeyBalance()
        {
            var chart = stream(6);
            // Primary 5 ms early, secondary 15 ms late, alternating; plus one stray primary press after the end.
            var taps = chart.Notes.Select((n, i) => i % 2 == 0 ? new DrillTap(n.TimeNanos - 5 * ms, TapKey.Primary) : new DrillTap(n.TimeNanos + 15 * ms, TapKey.Secondary))
                            .Append(new DrillTap(chart.DurationNanos + 900 * ms, TapKey.Primary));
            var analysis = play(chart, taps);

            Assert.That(analysis.Primary, Is.EqualTo(new KeyUsage(4, 3, -5)));
            Assert.That(analysis.Secondary, Is.EqualTo(new KeyUsage(3, 3, 15)));
        }

        [Test]
        public void TestChatterIsSameKeyWithinTenMilliseconds()
        {
            var chart = stream(4);
            var taps = new[]
            {
                new DrillTap(0, TapKey.Primary),
                new DrillTap(4 * ms, TapKey.Primary), // chatter
                new DrillTap(6 * ms, TapKey.Secondary), // other key: not chatter
                new DrillTap(125 * ms, TapKey.Secondary),
                new DrillTap(135 * ms, TapKey.Secondary), // exactly 10 ms: not chatter
                new DrillTap(250 * ms, TapKey.Primary),
                new DrillTap(259 * ms, TapKey.Primary), // chatter
            };

            Assert.That(play(chart, taps).ChatterTaps, Is.EqualTo(new[] { 1, 6 }));
        }

        [TestCase(17, new[] { 8, 9 })]
        [TestCase(129, new[] { 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 9 })]
        [TestCase(5, new[] { 5 })]
        public void TestWindowsAreEven(int notes, int[] sizes)
        {
            var chart = stream(Math.Max(2, notes));
            var analysis = play(chart, chart.Notes.Select(n => new DrillTap(n.TimeNanos, TapKey.Primary)));
            Assert.That(analysis.OverTime.Select(w => w.Notes), Is.EqualTo(sizes));
        }

        [Test]
        public void TestTimedSpeedIsOverTheWholeTime()
        {
            var chart = new SpeedTestDrill { Seconds = 10 }.Generate();
            var taps = Enumerable.Range(0, 51).Select(i => new DrillTap(i * 100 * ms, (TapKey)(i % 2)));
            var analysis = play(chart, taps);

            Assert.That(analysis.Speed, Is.EqualTo((51, 10.0, 5.1)), "51 taps in a 10 s test, whenever they stopped");
            Assert.That(analysis.OverTime, Is.Empty);
        }

        [Test]
        public void TestSpeedCantBeGamedWithTwoQuickTaps()
        {
            var chart = new SpeedTestDrill { Seconds = 10 }.Generate();
            var analysis = play(chart, new[] { new DrillTap(0, TapKey.Primary), new DrillTap(1 * ms, TapKey.Secondary) });
            Assert.That(analysis.Speed.TapsPerSecond, Is.EqualTo(0.2).Within(1e-9));
        }

        [Test]
        public void TestChatterDoesntCountTowardsSpeed()
        {
            var chart = new SpeedTestDrill { Seconds = 1 }.Generate();
            var taps = new[] { new DrillTap(0, TapKey.Primary), new DrillTap(3 * ms, TapKey.Primary), new DrillTap(100 * ms, TapKey.Secondary) };
            Assert.That(play(chart, taps).Speed, Is.EqualTo((2, 1.0, 2.0)));
        }

        [Test]
        public void TestCountedSpeedIsOverTheTimeToTheTarget()
        {
            var chart = new SpeedTestDrill { Taps = 50 }.Generate();
            var analysis = play(chart, Enumerable.Range(0, 50).Select(i => new DrillTap(i * 100 * ms, (TapKey)(i % 2))));
            Assert.That(analysis.Speed.TapsPerSecond, Is.EqualTo(10).Within(1e-9), "50 taps: 49 intervals in 4.9 s");

            var short_ = play(chart, Enumerable.Range(0, 20).Select(i => new DrillTap(i * 100 * ms, (TapKey)(i % 2))));
            Assert.That(short_.Speed.TapsPerSecond, Is.Zero, "didn't reach the target");
        }

        [Test]
        public void TestTapsOutsideTheTestDontCount()
        {
            // A log with far more taps than the test had (a forged one, or a bug): only the test's own count.
            var counted = new SpeedTestDrill { Taps = 50 }.Generate();
            var tooMany = Enumerable.Range(0, 5000).Select(i => new DrillTap(i * 100 * ms, (TapKey)(i % 2)));
            Assert.That(play(counted, tooMany).Speed, Is.EqualTo((50, 4.9, 10.0)).Using<(int, double, double)>((a, b) =>
                a.Item1 == b.Item1 && Math.Abs(a.Item2 - b.Item2) < 1e-9 && Math.Abs(a.Item3 - b.Item3) < 1e-9));

            var timed = new SpeedTestDrill { Seconds = 1 }.Generate();
            var past = Enumerable.Range(0, 50).Select(i => new DrillTap(i * 100 * ms, (TapKey)(i % 2)));
            Assert.That(play(timed, past).Speed, Is.EqualTo((11, 1.0, 11.0)), "0 to 1000 ms inclusive");
        }

        [Test]
        public void TestEmptyRun()
        {
            var chart = stream(4);
            var analysis = play(chart, Array.Empty<DrillTap>());

            Assert.That(analysis.Stats.Miss, Is.EqualTo(4));
            Assert.That(analysis.EarlyHits + analysis.LateHits, Is.Zero);
            Assert.That(analysis.Primary, Is.EqualTo(new KeyUsage(0, 0, 0)));
            Assert.That(analysis.Speed, Is.EqualTo((0, 0.0, 0.0)));
        }
    }
}
