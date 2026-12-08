using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Offbeat.Core.Drills;

namespace Offbeat.Core.Tests.Drills
{
    [TestFixture]
    public class DrillJudgeTest
    {
        private const long ms = 1_000_000;

        // OD 5: 300 ±49.5 ms, 100 ±99.5, 50 ±149.5, miss ±400.
        private static readonly HitWindows od5 = new HitWindows(5);

        [TestCase(0, 79.5, 139.5, 199.5)]
        [TestCase(5, 49.5, 99.5, 149.5)]
        [TestCase(10, 19.5, 59.5, 99.5)]
        [TestCase(8, 31.5, 75.5, 119.5)] // 80 − 6 × 8 = 32 → 31.5; 140 − 8 × 8 = 76 → 75.5; 200 − 10 × 8 = 120 → 119.5
        [TestCase(7.5, 34.5, 79.5, 124.5)] // 35 → 34.5; 80 → 79.5; 125 → 124.5
        [TestCase(2.3, 65.5, 120.5, 176.5)] // 66.2 → 65.5; 121.6 → 120.5; 177 → 176.5
        public void TestWindowsMatchOsu(double od, double great, double okay, double meh)
        {
            var windows = new HitWindows(od);
            Assert.That(windows.GreatNanos / 1e6, Is.EqualTo(great));
            Assert.That(windows.OkNanos / 1e6, Is.EqualTo(okay));
            Assert.That(windows.MehNanos / 1e6, Is.EqualTo(meh));
        }

        [TestCase(49_500_000L, HitResult.Great)]
        [TestCase(49_500_001L, HitResult.Ok)]
        [TestCase(-99_500_000L, HitResult.Ok)]
        [TestCase(-99_500_001L, HitResult.Meh)]
        [TestCase(149_500_000L, HitResult.Meh)]
        [TestCase(-150_000_000L, HitResult.Miss)]
        [TestCase(-400_000_000L, HitResult.Miss)]
        [TestCase(-400_000_001L, null)]
        public void TestResultEdgesAreInclusive(long offset, HitResult? expected)
        {
            Assert.That(od5.ResultFor(offset), Is.EqualTo(expected));
        }

        [Test]
        public void TestOdRange()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => _ = new HitWindows(-0.1));
            Assert.Throws<ArgumentOutOfRangeException>(() => _ = new HitWindows(10.1));
            Assert.Throws<ArgumentOutOfRangeException>(() => _ = new HitWindows(double.NaN));
        }

        [Test]
        public void TestCleanRun()
        {
            var chart = stream(8);
            var judge = DrillJudge.Replay(chart, od5, chart.Notes.Select((n, i) => new DrillTap(n.TimeNanos + (i % 2 == 0 ? 10 : -10) * ms, i % 2 == 0 ? TapKey.Primary : TapKey.Secondary)));
            var stats = judge.Stats;

            Assert.That(stats.Great, Is.EqualTo(8));
            Assert.That(stats.Accuracy, Is.EqualTo(1));
            Assert.That(stats.MaxCombo, Is.EqualTo(8));
            Assert.That(stats.MeanErrorMs, Is.EqualTo(0).Within(1e-9));
            Assert.That(stats.UnstableRate, Is.EqualTo(100).Within(1e-9), "±10 ms → sd 10 → UR 100");
            Assert.That(stats.WrongKeys, Is.Zero);
        }

        [Test]
        public void TestPassedNoteIsMissedByTheNextTap()
        {
            // 120 BPM 1/4: notes every 125 ms. Skip note 1: a tap at 280 ms is past its 50 window (149.5 ms), so it's missed
            // and the tap goes to note 2.
            var chart = stream(3, bpm: 120);
            var judge = new DrillJudge(chart, od5);

            judge.Tap(tap(0, TapKey.Primary));
            Assert.That(judge.Judgements, Has.Count.EqualTo(1));

            var j = judge.Tap(tap(280, TapKey.Primary));

            Assert.That(judge.Judgements.Select(x => x.Result), Is.EqualTo(new[] { HitResult.Great, HitResult.Miss, HitResult.Great }));
            Assert.That(judge.Judgements[1].OffsetNanos, Is.Null, "passed, not tapped");
            Assert.That(j!.Value.NoteIndex, Is.EqualTo(2));
            Assert.That(judge.Stats.Combo, Is.EqualTo(1));
            Assert.That(judge.Stats.MaxCombo, Is.EqualTo(1));
        }

        [Test]
        public void TestNoteStillHittableJustInsideItsWindow()
        {
            // 60 BPM: 250 ms apart. A tap 149 ms late still hits note 0, not note 1.
            var judge = new DrillJudge(stream(2, bpm: 60), od5);
            var j = judge.Tap(tap(149, TapKey.Primary));
            Assert.That(j, Is.EqualTo(new Judgement(0, HitResult.Meh, 149 * ms, TapKey.Primary, false)));
        }

        [Test]
        public void TestEarlyTapIsAnEarlyMiss()
        {
            var judge = new DrillJudge(stream(2, bpm: 60), od5);
            var j = judge.Tap(tap(-300, TapKey.Primary));
            Assert.That(j!.Value.Result, Is.EqualTo(HitResult.Miss));
            Assert.That(j.Value.OffsetNanos, Is.EqualTo(-300 * ms));
        }

        [Test]
        public void TestFarTooEarlyIsIgnored()
        {
            var judge = new DrillJudge(stream(2, bpm: 60), od5);
            Assert.That(judge.Tap(tap(-401, TapKey.Primary)), Is.Null);
            Assert.That(judge.Judgements, Is.Empty);
            Assert.That(judge.Stats.StrayTaps, Is.EqualTo(1));
        }

        [Test]
        public void TestOvertappingTakesTheNextNoteEarly()
        {
            // As in osu!: an extra tap in a stream is judged against the next note.
            var judge = new DrillJudge(stream(3, bpm: 200), od5); // 75 ms apart
            judge.Tap(tap(0, TapKey.Primary));
            var extra = judge.Tap(tap(10, TapKey.Secondary));

            Assert.That(extra!.Value.NoteIndex, Is.EqualTo(1));
            Assert.That(extra.Value.Result, Is.EqualTo(HitResult.Ok), "65 ms early");
        }

        [Test]
        public void TestTapsAfterTheEndAreStray()
        {
            var judge = new DrillJudge(stream(1), od5);
            judge.Tap(tap(0, TapKey.Primary));
            Assert.That(judge.Tap(tap(5, TapKey.Primary)), Is.Null);
            Assert.That(judge.Stats.StrayTaps, Is.EqualTo(1));
            Assert.That(judge.IsComplete);
        }

        [Test]
        public void TestFinishMissesTheRest()
        {
            var judge = new DrillJudge(stream(4), od5);
            judge.Tap(tap(0, TapKey.Primary));
            judge.Finish();

            Assert.That(judge.Stats.Miss, Is.EqualTo(3));
            Assert.That(judge.Stats.Accuracy, Is.EqualTo(0.25));
            Assert.That(judge.IsComplete);
        }

        [Test]
        public void TestWrongKeyLenientCountsButHits()
        {
            var chart = new StreamDrill { Bpm = 120, Notes = 2, TapStyle = TapStyle.Alternate }.Generate();
            var judge = DrillJudge.Replay(chart, od5, new[] { tap(0, TapKey.Primary), tap(125, TapKey.Primary) });

            Assert.That(judge.Judgements[1].Result, Is.EqualTo(HitResult.Great));
            Assert.That(judge.Judgements[1].WrongKey);
            Assert.That(judge.Stats.WrongKeys, Is.EqualTo(1));
            Assert.That(judge.Stats.MaxCombo, Is.EqualTo(2));
        }

        [Test]
        public void TestWrongKeyStrictBreaksCombo()
        {
            var chart = new AlternateCheckDrill { Bpm = 120, Notes = 3, Strict = true }.Generate();
            var judge = DrillJudge.Replay(chart, od5, new[] { tap(0, TapKey.Primary), tap(125, TapKey.Primary), tap(250, TapKey.Primary) });

            Assert.That(judge.Judgements.Select(j => j.Result), Is.EqualTo(new[] { HitResult.Great, HitResult.Miss, HitResult.Great }));
            Assert.That(judge.Judgements[1].WrongKey);
            Assert.That(judge.Judgements[1].OffsetNanos, Is.EqualTo(0), "the tap is still recorded");
            Assert.That(judge.Stats.UnstableRate, Is.Zero, "misses aren't in the unstable rate");
        }

        [Test]
        public void TestAnyKeyNotesTakeEitherKey()
        {
            var chart = new StreamDrill { Bpm = 120, Notes = 2, TapStyle = TapStyle.Any }.Generate();
            var judge = DrillJudge.Replay(chart, od5, new[] { tap(0, TapKey.Secondary), tap(125, TapKey.Secondary) });
            Assert.That(judge.Stats.WrongKeys, Is.Zero);
        }

        [Test]
        public void TestTapsMustBeInOrder()
        {
            var judge = new DrillJudge(stream(4), od5);
            judge.Tap(tap(10, TapKey.Primary));
            Assert.Throws<ArgumentException>(() => judge.Tap(tap(9, TapKey.Primary)));
            Assert.DoesNotThrow(() => judge.Tap(tap(10, TapKey.Secondary)), "simultaneous taps are fine");
        }

        [Test]
        public void TestHostileTapsAreRefusedNotCrashed()
        {
            var judge = new DrillJudge(stream(4), od5);
            Assert.Throws<ArgumentException>(() => judge.Tap(new DrillTap(long.MinValue, TapKey.Primary)));
            Assert.Throws<ArgumentException>(() => judge.Tap(new DrillTap(long.MaxValue, TapKey.Primary)));
            Assert.Throws<ArgumentException>(() => judge.Tap(new DrillTap(0, (TapKey)7)));
            Assert.That(judge.Taps, Is.Empty, "nothing recorded");

            Assert.DoesNotThrow(() => judge.Tap(new DrillTap(-DrillJudge.MAX_ABS_TAP_NANOS, TapKey.Primary)));
            Assert.DoesNotThrow(() => judge.Tap(new DrillTap(DrillJudge.MAX_ABS_TAP_NANOS, TapKey.Primary)));
            Assert.That(od5.ResultFor(long.MinValue), Is.Null);
        }

        [Test]
        public void TestTapsBeyondTheCapAreIgnored()
        {
            var judge = new DrillJudge(stream(4), od5);
            for (int i = 0; i < DrillJudge.MAX_TAPS + 10; i++)
                judge.Tap(new DrillTap(i * ms, TapKey.Primary));
            Assert.That(judge.Taps, Has.Count.EqualTo(DrillJudge.MAX_TAPS));
        }

        [Test]
        public void TestSnapshotCountsOverdueNotesWithoutJudgingThem()
        {
            var judge = new DrillJudge(stream(4, bpm: 120), od5); // 0, 125, 250, 375
            judge.Tap(tap(0, TapKey.Primary));

            var now = judge.Snapshot(300 * ms); // note 1's 50 window closed at 274.5 ms; note 2's is still open

            Assert.That(now.Miss, Is.EqualTo(1));
            Assert.That(now.Combo, Is.Zero);
            Assert.That(now.MaxCombo, Is.EqualTo(1));
            Assert.That(now.Accuracy, Is.EqualTo(0.5));
            Assert.That(judge.Judgements, Has.Count.EqualTo(1), "nothing judged by looking");
            Assert.That(judge.Stats.Miss, Is.Zero);
        }

        /// <summary>The acceptance test: a live run, polled at arbitrary moments, judges exactly as a replay of its log.</summary>
        [Test]
        public void TestReplayReproducesTheLiveRun()
        {
            var chart = new RhythmDrill { Seed = 99, Bpm = 170, Snaps = RhythmSnaps.Half | RhythmSnaps.Third | RhythmSnaps.Quarter | RhythmSnaps.Rest, Beats = 128 }.Generate();
            var random = new DrillRandom(4);
            var live = new DrillJudge(chart, new HitWindows(8));
            var log = new List<DrillTap>();
            long time = -200 * ms;

            foreach (var note in chart.Notes)
            {
                // Mostly near the note, sometimes skipped, sometimes doubled, sometimes wildly off.
                int kind = random.NextInt(20);
                if (kind == 0)
                    continue;

                int count = kind == 1 ? 2 : 1;
                for (int i = 0; i < count; i++)
                {
                    long error = kind == 2 ? random.NextInt(-300, 300) * ms : random.NextInt(-60_000, 60_000) * 1000L;
                    time = Math.Max(time, note.TimeNanos + error);
                    var t = new DrillTap(time, (TapKey)random.NextInt(2));
                    log.Add(t);
                    live.Tap(t);

                    // The live view polls at odd moments; that must not affect anything.
                    _ = live.Snapshot(time + random.NextInt(0, 500) * ms);
                }
            }

            live.Finish();
            var replay = DrillJudge.Replay(chart, new HitWindows(8), log);

            Assert.That(replay.Judgements, Is.EqualTo(live.Judgements));
            Assert.That(replay.Stats, Is.EqualTo(live.Stats));
            Assert.That(live.Judgements, Has.Count.EqualTo(chart.Notes.Count));
            Assert.That(live.Stats.Great + live.Stats.Ok + live.Stats.Meh, Is.GreaterThan(chart.Notes.Count / 2), "a plausible run");
        }

        private static DrillChart stream(int notes, double bpm = 180) => new StreamDrill { Bpm = bpm, Notes = Math.Max(2, notes), TapStyle = TapStyle.Any }.Generate() is var c && notes == 1
            ? new DrillChart(c.Spec, c.Notes.Take(1).ToList())
            : c;

        private static DrillTap tap(long timeMs, TapKey key) => new DrillTap(timeMs * ms, key);
    }
}
