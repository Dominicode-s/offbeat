using System;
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
            var spec = new SpeedTestDrill { Taps = 50 };
            var chart = spec.Generate();
            DrillSetRun taps(int every) => new DrillSetRun(0, chart, DrillJudge.Replay(chart, od8, Enumerable.Range(0, 50).Select(i => new DrillTap(i * every * ms, TapKey.Primary))));

            var fast = summary(spec, true, taps(100));
            var slow = summary(spec, true, taps(125));

            Assert.That(fast.TapsPerSecond, Is.EqualTo(10).Within(1e-9));
            Assert.That(fast.IsBetterThan(slow, spec), Is.True);
            Assert.That(slow.IsBetterThan(fast, spec), Is.False);
        }

        [Test]
        public void TestLenientAlternateCheckCountsWrongKeysAsMisses()
        {
            var spec = new AlternateCheckDrill { Bpm = 120, Notes = 16, Strict = false };
            var chart = spec.Generate();
            DrillSummary play(Func<DrillNote, TapKey?> key, long error = 0)
            {
                var taps = chart.Notes.Where(n => key(n) != null)
                                .Select(n => new DrillTap(n.TimeNanos + (n.Index % 2 == 0 ? error : -error) * ms, key(n)!.Value));
                var judge = DrillJudge.Replay(chart, od8, taps);
                return summary(spec, true, new DrillSetRun(0, chart, judge));
            }

            var alternated = play(n => (TapKey)(n.Index % 2), error: 20);
            var oneWrong = play(n => n.Index == 5 ? TapKey.Primary : (TapKey)(n.Index % 2));
            var singleTapped = play(_ => TapKey.Primary);
            var nothing = play(_ => null);
            var everyOther = play(n => n.Index % 2 == 0 ? TapKey.Primary : null);

            Assert.That(singleTapped.WrongKeys, Is.EqualTo(8));
            Assert.That(singleTapped.Accuracy, Is.EqualTo(1), "lenient: wrong keys don't cost accuracy");
            Assert.That(singleTapped.KeyedAccuracy, Is.EqualTo(0.5));
            Assert.That(oneWrong.KeyedAccuracy, Is.EqualTo(15 / 16.0));

            Assert.That(alternated.IsBetterThan(singleTapped, spec), Is.True, "the drill checks alternation");
            Assert.That(alternated.IsBetterThan(oneWrong, spec), Is.True);
            Assert.That(oneWrong.IsBetterThan(nothing, spec), Is.True, "not tapping can't win");
            Assert.That(oneWrong.IsBetterThan(everyOther, spec), Is.True, "nor can skipping the awkward notes");
            Assert.That(alternated.Compare(singleTapped, spec).On, Is.EqualTo(RankedOn.KeyedAccuracy));
        }

        [Test]
        public void TestCompareSaysWhatDecided()
        {
            var spec = new StreamDrill { Bpm = 120, Notes = 16 };
            var chart = spec.Generate();
            var tight = summary(spec, true, play(0, chart, 0, wobbleMs: 2));
            var loose = summary(spec, true, play(0, chart, 0, wobbleMs: 8));
            var missing = summary(spec, true, play(0, chart, 0, skip: 1));

            Assert.That(tight.Compare(loose, spec), Is.EqualTo((true, RankedOn.UnstableRate)));
            Assert.That(loose.Compare(missing, spec), Is.EqualTo((true, RankedOn.Accuracy)));
            Assert.That(tight.Compare(tight, spec), Is.EqualTo((false, RankedOn.Tie)));
        }

        [Test]
        public void TestLadderTieBreaksOnTheTopClearedSet()
        {
            var ladder = new BpmLadderDrill { StartBpm = 150, StepBpm = 10, NotesPerSet = 16, MaxUnstableRate = 120, MaxSets = 3 };

            // Both clear 160. A fights on through 170 with loose hits; B gives up there. B's overall UR is lower; A's 160 set is tighter.
            var a = summary(ladder, true, play(0, ladder.GenerateSet(0), 0, wobbleMs: 4), play(1, ladder.GenerateSet(1), 0, wobbleMs: 2),
                play(2, ladder.GenerateSet(2), 0, wobbleMs: 30));
            var b = summary(ladder, true, play(0, ladder.GenerateSet(0), 0, wobbleMs: 4), play(1, ladder.GenerateSet(1), 0, wobbleMs: 5),
                play(2, ladder.GenerateSet(2), 0, take: 3));

            Assert.That(a.TopBpm, Is.EqualTo(160));
            Assert.That(b.TopBpm, Is.EqualTo(160));
            Assert.That(b.UnstableRate, Is.LessThan(a.UnstableRate), "the trap");
            Assert.That(a.TopSetUnstableRate, Is.EqualTo(20).Within(1e-9));
            Assert.That(a.IsBetterThan(b, ladder), Is.True);
        }

        [Test]
        public void TestEmptyRun()
        {
            var s = summary(new StreamDrill(), false);
            Assert.That(s, Is.EqualTo(new DrillSummary(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, false)));
        }
    }
}
