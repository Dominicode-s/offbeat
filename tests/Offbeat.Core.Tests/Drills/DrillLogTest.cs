using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Offbeat.Core.Drills;

namespace Offbeat.Core.Tests.Drills
{
    [TestFixture]
    public class DrillLogTest
    {
        private const long ms = 1_000_000;

        private static DrillRun played(DrillSpec spec, double od = 8)
        {
            var random = new DrillRandom(17);
            var windows = new HitWindows(od);
            var sets = new List<DrillSetRun>();

            // As the player plays it: a ladder carries on only while a set meets the bar.
            for (int set = 0; ; set++)
            {
                var chart = spec is BpmLadderDrill ladder ? ladder.GenerateSet(set) : spec.Generate();
                var judge = new DrillJudge(chart, windows);
                long last = long.MinValue;

                IEnumerable<long> times = spec is SpeedTestDrill
                    ? Enumerable.Range(0, 60).Select(i => i * 90 * ms)
                    : chart.Notes.Where(_ => random.NextInt(10) > 0).Select(n => n.TimeNanos + random.NextInt(-40, 40) * ms);

                foreach (long t in times)
                {
                    last = Math.Max(last, t);
                    judge.Tap(new DrillTap(last, (TapKey)random.NextInt(2)));
                }

                judge.Finish();
                sets.Add(new DrillSetRun(set, chart, judge));

                if (spec is not BpmLadderDrill l || !DrillRun.LadderContinues(l, set, judge.Stats))
                    break;
            }

            return new DrillRun(spec, od, sets, true);
        }

        public static IEnumerable<DrillSpec> Specs()
        {
            yield return new StreamDrill { Seed = 3, Bpm = 190, Notes = 200 };
            yield return new RhythmDrill { Seed = 8, Bpm = 160, Beats = 64, Snaps = RhythmSnaps.Half | RhythmSnaps.Third | RhythmSnaps.Quarter | RhythmSnaps.Rest };
            yield return new BpmLadderDrill { Seed = 1, StartBpm = 150, StepBpm = 10, NotesPerSet = 32, MaxSets = 5 };
            yield return new SpeedTestDrill { Seconds = 10 };
        }

        [TestCaseSource(nameof(Specs))]
        public void TestRescoringReproducesTheRun(DrillSpec spec)
        {
            var run = played(spec);
            var log = DrillLog.Read(DrillLog.Write(run));
            var rescored = DrillLog.Rescore(DrillJson.Deserialize(DrillJson.Serialize(spec)), run.OverallDifficulty, log, run.Completed);

            Assert.That(rescored.Sets, Has.Count.EqualTo(run.Sets.Count));
            for (int i = 0; i < run.Sets.Count; i++)
            {
                Assert.That(rescored.Sets[i].Judge.Judgements, Is.EqualTo(run.Sets[i].Judge.Judgements));
                Assert.That(rescored.Sets[i].Judge.Taps, Is.EqualTo(run.Sets[i].Judge.Taps));
            }

            Assert.That(DrillSummary.Of(rescored), Is.EqualTo(DrillSummary.Of(run)));
        }

        [Test]
        public void TestFormat()
        {
            var spec = new StreamDrill { Bpm = 120, Notes = 2 };
            var chart = spec.Generate();
            var run = new DrillRun(spec, 8, new[] { new DrillSetRun(0, chart, DrillJudge.Replay(chart, new HitWindows(8), new[] { new DrillTap(-3, TapKey.Secondary) })) }, true);

            Assert.That(Convert.ToHexString(DrillLog.Write(run)), Is.EqualTo("4F4244" + "4C" + "01" + "01000000" + "00000000" + "01000000" + "FDFFFFFFFFFFFFFF" + "01"));
        }

        private static byte[] valid() => DrillLog.Write(played(new StreamDrill { Bpm = 150, Notes = 16 }));

        public static IEnumerable<TestCaseData> Corrupt()
        {
            yield return new TestCaseData((Func<byte[]>)(() => Array.Empty<byte>()), "empty");
            yield return new TestCaseData((Func<byte[]>)(() => { var b = valid(); b[0] = (byte)'X'; return b; }), "magic");
            yield return new TestCaseData((Func<byte[]>)(() => { var b = valid(); b[4] = 2; return b; }), "version");
            yield return new TestCaseData((Func<byte[]>)(() => valid()[..^3]), "truncated");
            yield return new TestCaseData((Func<byte[]>)(() => [.. valid(), 0]), "trailing");
            yield return new TestCaseData((Func<byte[]>)(() => { var b = valid(); BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(5), 51); return b; }), "set count");
            yield return new TestCaseData((Func<byte[]>)(() => { var b = valid(); BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(13), int.MaxValue); return b; }), "tap count");
            yield return new TestCaseData((Func<byte[]>)(() => { var b = valid(); b[17 + 8] = 2; return b; }), "key");
            yield return new TestCaseData((Func<byte[]>)(() => { var b = valid(); BinaryPrimitives.WriteInt64LittleEndian(b.AsSpan(17), long.MinValue); return b; }), "time");
            yield return new TestCaseData((Func<byte[]>)(() => { var b = valid(); BinaryPrimitives.WriteInt64LittleEndian(b.AsSpan(17 + 9), -1_000 * ms); return b; }), "order");
        }

        [TestCaseSource(nameof(Corrupt))]
        public void TestCorruptLogsAreRefused(Func<byte[]> data, string what)
        {
            Assert.Throws<FormatException>(() => DrillLog.Read(data()), what);
        }

        [Test]
        public void TestLogMustFitTheSpec()
        {
            var ladder = new BpmLadderDrill { StartBpm = 150, StepBpm = 10, NotesPerSet = 32, MaxSets = 3 };
            var none = Array.Empty<DrillTap>();

            Assert.Throws<FormatException>(() => DrillLog.Rescore(ladder, 8, new[] { new DrillLogSet(1, none) }, true), "ladder starts at set 0");
            Assert.Throws<FormatException>(() => DrillLog.Rescore(ladder, 8, new[] { new DrillLogSet(0, none), new DrillLogSet(2, none) }, true), "no skipping");
            Assert.Throws<FormatException>(() => DrillLog.Rescore(ladder, 8, Enumerable.Range(0, 4).Select(i => new DrillLogSet(i, none)).ToArray(), true), "past the last set");
            Assert.Throws<FormatException>(() => DrillLog.Rescore(new StreamDrill(), 8, new[] { new DrillLogSet(0, none), new DrillLogSet(1, none) }, true), "one set");
            Assert.That(DrillLog.Rescore(new StreamDrill(), 8, Array.Empty<DrillLogSet>(), false).Sets, Is.Empty, "nothing played");
        }

        [Test]
        public void TestLadderRulesAreEnforced()
        {
            var ladder = new BpmLadderDrill { StartBpm = 150, StepBpm = 10, NotesPerSet = 16, MaxUnstableRate = 100, MaxSets = 4 };
            DrillLogSet perfect(int set) => new DrillLogSet(set, ladder.GenerateSet(set).Notes.Select(n => new DrillTap(n.TimeNanos, TapKey.Primary)).ToArray());
            var empty = Array.Empty<DrillTap>();

            Assert.That(DrillLog.Rescore(ladder, 8, new[] { perfect(0), perfect(1), new DrillLogSet(2, empty) }, true).Sets, Has.Count.EqualTo(3));
            Assert.Throws<FormatException>(() => DrillLog.Rescore(ladder, 8, new[] { new DrillLogSet(0, empty), perfect(1) }, true), "carried on after a failed set");
            Assert.Throws<FormatException>(() => DrillLog.Rescore(ladder, 8, new[] { perfect(0), perfect(1) }, true), "finished on a set that would carry on");
            Assert.That(DrillLog.Rescore(ladder, 8, new[] { perfect(0), perfect(1) }, false).Sets, Has.Count.EqualTo(2), "stopped in the pause: fine");
            Assert.That(DrillLog.Rescore(ladder, 8, Enumerable.Range(0, 4).Select(perfect).ToArray(), true).Sets, Has.Count.EqualTo(4), "ran out of sets");
        }

        [Test]
        public void TestSpeedTestLimitsAreEnforced()
        {
            var timed = new SpeedTestDrill { Seconds = 1 };
            var counted = new SpeedTestDrill { Taps = 2 };
            static DrillLogSet taps(params long[] times) => new DrillLogSet(0, times.Select(t => new DrillTap(t * ms, TapKey.Primary)).ToArray());

            Assert.DoesNotThrow(() => DrillLog.Rescore(timed, 8, new[] { taps(0, 500, 1000) }, true));
            Assert.Throws<FormatException>(() => DrillLog.Rescore(timed, 8, new[] { taps(0, 500, 1001) }, true), "past the limit");
            Assert.Throws<FormatException>(() => DrillLog.Rescore(timed, 8, new[] { taps(5, 500) }, true), "starts at the first tap");
            Assert.Throws<FormatException>(() => DrillLog.Rescore(counted, 8, new[] { taps(0, 1, 2) }, true), "past the target");
            Assert.Throws<FormatException>(() => DrillLog.Rescore(counted, 8, new[] { taps(0) }, true), "finished short of the target");
            Assert.DoesNotThrow(() => DrillLog.Rescore(counted, 8, new[] { taps(0) }, false), "stopped short: fine");
        }
    }
}
