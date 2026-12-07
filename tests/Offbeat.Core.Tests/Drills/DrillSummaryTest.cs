using System.Linq;
using NUnit.Framework;
using Offbeat.Core.Drills;

namespace Offbeat.Core.Tests.Drills
{
    [TestFixture]
    public class DrillSummaryTest
    {
        private const long ms = 1_000_000;
        private static readonly HitWindows od8 = new HitWindows(8);

        private static DrillSetRun play(int set, DrillChart chart, long errorMs, int skip = 0, int wobbleMs = 0, int take = int.MaxValue) =>
            new DrillSetRun(set, chart, DrillJudge.Replay(chart, od8,
                chart.Notes.Skip(skip).Take(take).Select((n, i) => new DrillTap(n.TimeNanos + (errorMs + (i % 2 == 0 ? wobbleMs : -wobbleMs)) * ms, TapKey.Primary))));

        private static DrillSummary summary(DrillSpec spec, bool completed, params DrillSetRun[] sets) =>
            DrillSummary.Of(new DrillRun(spec, 8, sets, completed));

        [Test]
        public void TestCombinesSets()
        {
            var ladder = new BpmLadderDrill { StartBpm = 150, StepBpm = 10, NotesPerSet = 16, MaxUnstableRate = 120, MaxSets = 3 };
            var s = summary(ladder, true,
                play(0, ladder.GenerateSet(0), 4, wobbleMs: 2),
                play(1, ladder.GenerateSet(1), 4, wobbleMs: 5),
                play(2, ladder.GenerateSet(2), 4, take: 8)); // stopped tapping halfway

            Assert.That(s.Great + s.Ok + s.Meh + s.Miss, Is.EqualTo(48));
            Assert.That(s.Miss, Is.EqualTo(8));
            Assert.That(s.MeanErrorMs, Is.EqualTo(4).Within(1e-9));
            Assert.That(s.MaxCombo, Is.EqualTo(16));
            Assert.That(s.TopBpm, Is.EqualTo(160), "set 2 missed half its notes, so 160 was the top cleared");
            Assert.That(s.Taps, Is.EqualTo(40));
        }

        [Test]
        public void TestAccuracyThenUnstableRate()
        {
            var spec = new StreamDrill { Bpm = 120, Notes = 16 };
            var chart = spec.Generate();
            var tight = summary(spec, true, play(0, chart, 0, wobbleMs: 2));
            var loose = summary(spec, true, play(0, chart, 0, wobbleMs: 8));
            var missing = summary(spec, true, play(0, chart, 0, skip: 1));

            Assert.That(tight.Accuracy, Is.EqualTo(loose.Accuracy), "all 300s either way");
            Assert.That(tight.IsBetterThan(loose, spec), Is.True, "same accuracy: lower UR wins");
            Assert.That(loose.IsBetterThan(tight, spec), Is.False);
            Assert.That(loose.IsBetterThan(missing, spec), Is.True, "accuracy first");
        }

        [Test]
        public void TestStoppedRunsNeverBeatFinishedOnes()
        {
            var spec = new StreamDrill { Bpm = 120, Notes = 16 };
            var chart = spec.Generate();
            var stopped = summary(spec, false, play(0, chart, 0));
            var finished = summary(spec, true, play(0, chart, 0, skip: 8));

            Assert.That(stopped.IsBetterThan(finished, spec), Is.False);
            Assert.That(finished.IsBetterThan(stopped, spec), Is.True);
        }

        [Test]
        public void TestSpeedTestRanksByRate()
        {
            var spec = new SpeedTestDrill { Seconds = 10 };
            var chart = spec.Generate();
            DrillSetRun taps(int every) => new DrillSetRun(0, chart, DrillJudge.Replay(chart, od8, Enumerable.Range(0, 50).Select(i => new DrillTap(i * every * ms, TapKey.Primary))));

            var fast = summary(spec, true, taps(100));
            var slow = summary(spec, true, taps(125));

            Assert.That(fast.TapsPerSecond, Is.EqualTo(10).Within(1e-9));
            Assert.That(fast.IsBetterThan(slow, spec), Is.True);
            Assert.That(slow.IsBetterThan(fast, spec), Is.False);
        }

        [Test]
        public void TestEmptyRun()
        {
            var s = summary(new StreamDrill(), false);
            Assert.That(s, Is.EqualTo(new DrillSummary(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, false)));
        }
    }
}
