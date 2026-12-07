using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Offbeat.Core.Drills;
using Offbeat.Game.Drills;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;

namespace Offbeat.Game.Tests.Visual
{
    [TestFixture]
    public partial class TestSceneDrillResults : OffbeatTestScene
    {
        private const long ms = 1_000_000;
        private static readonly HitWindows od8 = new HitWindows(8);

        private DrillResults results = null!;

        private void show(Func<DrillRun> run, DrillSummary? best = null) => AddStep("show results", () => Child = new BasicScrollContainer
        {
            RelativeSizeAxes = Axes.Both,
            Padding = new MarginPadding(48),
            Child = results = new DrillResults(run(), DrillKeys.DEFAULT, best),
        });

        /// <summary>A stream played with an error from <paramref name="error"/> for each note (null to miss it), alternating keys.</summary>
        private static DrillRun stream(Func<int, double?> error, int notes = 128, bool completed = true, IEnumerable<DrillTap>? extra = null)
        {
            var spec = new StreamDrill { Bpm = 150, Notes = notes, TapStyle = TapStyle.Alternate };
            var chart = spec.Generate();
            var taps = chart.Notes
                            .Where(n => error(n.Index) != null)
                            .Select(n => new DrillTap(n.TimeNanos + (long)(error(n.Index)!.Value * ms), n.Index % 2 == 0 ? TapKey.Primary : TapKey.Secondary))
                            .Concat(extra ?? Array.Empty<DrillTap>())
                            .OrderBy(t => t.TimeNanos);
            return new DrillRun(spec, 8, new[] { new DrillSetRun(0, chart, DrillJudge.Replay(chart, od8, taps)) }, completed);
        }

        [Test]
        public void TestSteadyStream()
        {
            show(() => stream(i => i % 2 == 0 ? -6 : 9));
            AddAssert("accuracy headline", () => results.Headline == "100.00%");
            AddAssert("first run", () => results.IsPersonalBest);
            AddAssert("early and late", () => results.Notes.Any(n => n.StartsWith("Early 64 (−6.0 ms on average), late 64 (+9.0 ms)", StringComparison.Ordinal)));
            AddAssert("key balance with means", () => results.Notes.Any(n => n.Contains("Z / left button: 64 taps (50%), mean −6.0 ms; X / right button: 64 (50%), mean +9.0 ms")));
            AddAssert("graph", () => results.Graph != null);
            AddAssert("no chatter note", () => !results.Notes.Any(n => n.Contains("chatter")));
        }

        [Test]
        public void TestFatigueAndMisses()
        {
            // Tight for the first half, then wobbling ±30 ms and missing every tenth note.
            show(() => stream(i => i < 64 ? 0 : i % 10 == 0 ? null : (i % 2 == 0 ? 30 : -30)));
            AddAssert("loosened", () => results.Notes.Any(n => n.StartsWith("Your timing loosened", StringComparison.Ordinal)));
            AddAssert("misses counted", () => results.Summary.Miss == 6);
            AddAssert("graph range widened", () => results.Graph!.RangeMs >= 30);
        }

        [Test]
        public void TestChatter()
        {
            show(() => stream(_ => 0, extra: new[] { new DrillTap(4 * ms, TapKey.Primary), new DrillTap(804 * ms, TapKey.Primary) }));
            AddAssert("explained", () => results.Notes.Any(n => n.StartsWith("2 presses came within 10 ms", StringComparison.Ordinal)));
        }

        [Test]
        public void TestPersonalBest()
        {
            var worse = new DrillSummary(0.95, 120, 0, 100, 110, 18, 0, 0, 128, 0, 0, true);
            var better = new DrillSummary(1, 50, 0, 128, 128, 0, 0, 0, 128, 0, 0, true);

            show(() => stream(i => i % 2 == 0 ? -6 : 9), worse);
            AddAssert("new best", () => results.IsPersonalBest);
            show(() => stream(i => i % 2 == 0 ? -6 : 9), better);
            AddAssert("not a best", () => !results.IsPersonalBest);
        }

        [Test]
        public void TestLenientAlternateHeadlineCountsWrongKeys()
        {
            show(() =>
            {
                var spec = new AlternateCheckDrill { Bpm = 150, Notes = 16, Strict = false };
                var chart = spec.Generate();
                var taps = chart.Notes.Select(n => new DrillTap(n.TimeNanos, TapKey.Primary)); // single-tapped
                return new DrillRun(spec, 8, new[] { new DrillSetRun(0, chart, DrillJudge.Replay(chart, od8, taps)) }, true);
            });
            AddAssert("half, not 100%", () => results.Headline == "50.00%");
        }

        [Test]
        public void TestStopped()
        {
            show(() => stream(i => i < 30 ? 0 : null, completed: false));
            AddAssert("not a best", () => !results.IsPersonalBest);
        }

        [Test]
        public void TestSpeedTest()
        {
            show(() =>
            {
                var spec = new SpeedTestDrill { Seconds = 10 };
                var chart = spec.Generate();
                var taps = Enumerable.Range(0, 101).Select(i => new DrillTap(i * 80 * ms, (TapKey)(i % 2)));
                return new DrillRun(spec, 8, new[] { new DrillSetRun(0, chart, DrillJudge.Replay(chart, od8, taps)) }, true);
            });
            AddAssert("rate headline", () => results.Headline == "10.10 taps/s"); // 101 taps in 10 s
            AddAssert("no graph", () => results.Graph == null);
            AddAssert("balance without means", () => results.Notes.Any(n => n == "Z / left button: 51 taps (50%); X / right button: 50 (50%)."));
        }

        [Test]
        public void TestLadder()
        {
            show(() =>
            {
                var ladder = new BpmLadderDrill { StartBpm = 150, StepBpm = 10, NotesPerSet = 32, MaxUnstableRate = 100, MaxSets = 5 };
                var sets = new List<DrillSetRun>();
                for (int set = 0; set < 3; set++)
                {
                    var chart = ladder.GenerateSet(set);
                    int wobble = set == 2 ? 15 : 3; // set 2: UR 150, over the limit
                    var taps = chart.Notes.Select(n => new DrillTap(n.TimeNanos + (n.Index % 2 == 0 ? wobble : -wobble) * ms, TapKey.Primary));
                    sets.Add(new DrillSetRun(set, chart, DrillJudge.Replay(chart, od8, taps)));
                }

                return new DrillRun(ladder, 8, sets, true);
            });
            AddAssert("top cleared tempo", () => results.Headline == "160 BPM");
        }
    }
}
