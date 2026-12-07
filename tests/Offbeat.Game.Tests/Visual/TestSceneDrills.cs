using System.Linq;
using NUnit.Framework;
using Offbeat.Core.Drills;
using Offbeat.Core.Input;
using Offbeat.Game.Audio;
using Offbeat.Game.Drills;
using Offbeat.Game.Input;
using Offbeat.Game.Screens;
using Offbeat.Game.Store;
using Offbeat.Game.Tests.Store;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Sprites;
using osu.Framework.Screens;
using osu.Framework.Testing;

namespace Offbeat.Game.Tests.Visual
{
    [TestFixture]
    public partial class TestSceneDrills : OffbeatTestScene
    {
        [Test]
        public void TestLaneShowsTheNextSecond()
        {
            DrillLane lane = null!;
            var chart = new StreamDrill { Bpm = 120, Notes = 64, TapStyle = TapStyle.Alternate }.Generate(); // 125 ms apart
            var judge = new DrillJudge(chart, new HitWindows(8));

            AddStep("show lane", () => Child = lane = new DrillLane { Anchor = Anchor.Centre, Origin = Anchor.Centre });
            AddStep("before the start", () => lane.Show(chart, judge, -500_000_000));
            AddAssert("notes in the next second", () => lane.VisibleNotes == 5); // 0, 125, 250, 375, 500 ms from now
            AddStep("hit two", () =>
            {
                judge.Tap(new DrillTap(0, TapKey.Primary));
                judge.Tap(new DrillTap(125_000_000, TapKey.Secondary));
                lane.Show(chart, judge, 125_000_000);
            });
            AddAssert("judged notes gone", () => lane.VisibleNotes == 8); // 250 to 1125 ms
            AddStep("near the end", () => lane.Show(chart, judge, chart.DurationNanos));
            AddAssert("pool never overflows", () => lane.VisibleNotes <= 64);
        }

        [Test]
        public void TestLaneAfterAPause()
        {
            DrillLane lane = null!;
            var chart = new StreamDrill { Bpm = 180, Notes = 512, TapStyle = TapStyle.Any }.Generate(); // 12 notes a second
            var judge = new DrillJudge(chart, new HitWindows(8));

            AddStep("show lane", () => Child = lane = new DrillLane { Anchor = Anchor.Centre, Origin = Anchor.Centre });
            AddStep("six seconds without a tap", () => lane.Show(chart, judge, 6_000_000_000));
            AddAssert("the next second still shows", () => lane.VisibleNotes >= 12);
        }

        [Test]
        public void TestErrorBar()
        {
            HitErrorBar bar = null!;
            AddStep("show bar", () => Child = bar = new HitErrorBar(new HitWindows(8)) { Anchor = Anchor.Centre, Origin = Anchor.Centre });
            AddRepeatStep("hits", () => bar.Add(System.Random.Shared.Next(-60, 60) * 1_000_000L), 30);
            AddStep("mean", () => bar.SetMean(4));
            AddAssert("counted", () => bar.TicksShown == 30);
            AddStep("clear", () => bar.Clear());
            AddAssert("cleared", () => bar.TicksShown == 0);
        }

        [Test]
        public void TestScreenRefusesWithoutPreciseInput()
        {
            DrillsScreen screen = null!;

            AddStep("show drills", () =>
            {
                Child = new TestDependencies(
                    (typeof(TimedInputPump), new TimedInputPump(NullTimedInputSource.INSTANCE)),
                    (typeof(MetronomeHost), new MetronomeHost()))
                {
                    RelativeSizeAxes = Axes.Both,
                    Child = new ScreenStack(screen = new DrillsScreen()) { RelativeSizeAxes = Axes.Both },
                };
            });
            AddUntilStep("loaded", () => screen.IsLoaded);
            AddAssert("describes the stream", () => text(screen).Contains("Stream · 180 BPM · 128 notes · alternate"));
            AddAssert("explains the keys", () => text(screen).Contains("Tap with Z X or the mouse buttons."));

            for (int i = 0; i < 9; i++)
            {
                int index = i;
                AddAssert($"drill {index} refused", () => screen.StartDrill(index)?.Contains("Precise input") == true);
            }

            AddAssert("still on setup", () => screen.Player == null && text(screen).Contains("| Start |"));
        }

        [Test]
        public void TestRecentRunsReopen()
        {
            DrillsScreen screen = null!;
            TempDatabase temp = null!;
            RunStore runs = null!;

            AddStep("store two runs", () =>
            {
                temp = new TempDatabase();
                runs = new RunStore(temp.Database);
                var spec = new StreamDrill { Seed = 1, Bpm = 120, Notes = 32 };
                runs.Save(RunStoreTest.Played(spec, errorMs: 5), null); // the better one first
                runs.Save(RunStoreTest.Played(spec, errorMs: 30), null);
            });
            AddStep("show drills", () =>
            {
                Child = new TestDependencies(
                    (typeof(TimedInputPump), new TimedInputPump(NullTimedInputSource.INSTANCE)),
                    (typeof(MetronomeHost), new MetronomeHost()),
                    (typeof(RunStore), runs))
                {
                    RelativeSizeAxes = Axes.Both,
                    Child = new ScreenStack(screen = new DrillsScreen()) { RelativeSizeAxes = Axes.Both },
                };
            });
            AddUntilStep("loaded", () => screen.IsLoaded);
            AddAssert("listed", () => text(screen).Contains("Recent") && text(screen).Contains("Stream · 120 BPM · 32 notes · alternate · "));
            AddStep("open the older", () => screen.ShowStored(runs.Recent(2)[1]));
            AddAssert("results", () => screen.Results != null);
            AddAssert("a best in its day", () => screen.Results!.IsPersonalBest);
            AddStep("open the newer", () => screen.ShowStored(runs.Recent(2)[0]));
            AddAssert("not a best: the older one was better", () => !screen.Results!.IsPersonalBest);
            AddStep("clean up", () =>
            {
                Child = new osu.Framework.Graphics.Containers.Container();
                temp.Dispose();
            });
        }

        private static string text(Drawable root) =>
            "| " + string.Join(" | ", root.ChildrenOfType<SpriteText>().Where(t => t.Alpha > 0).Select(t => t.Text.ToString())) + " |";
    }
}
