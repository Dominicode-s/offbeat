using System.Linq;
using NUnit.Framework;
using Offbeat.Core.Drills;
using Offbeat.Core.Input;
using Offbeat.Game.Audio;
using Offbeat.Game.Drills;
using Offbeat.Game.Graphics;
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
        public void TestEmptyParagraphTakesNoRoom()
        {
            var paragraph = new Paragraph();
            Assert.That(paragraph.IsPresent, Is.False, "empty: not laid out");
            paragraph.Text = "Something to say.";
            Assert.That(paragraph.IsPresent, Is.True);
            Assert.That(paragraph.Text, Is.EqualTo("Something to say."));
            paragraph.Text = string.Empty;
            Assert.That(paragraph.IsPresent, Is.False);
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
            AddAssert("explains the keys", () => screen.ChildrenOfType<Paragraph>().Any(p => p.Text == "Tap with Z X or the mouse buttons."));

            AddStep("set a drill that can't be played", () => screen.Editor.Load(new StreamDrill { Bpm = 5, Notes = 128 }));
            AddAssert("can't be played", () => screen.Editor.Problem != null);
            AddAssert("says why beside Start, once", () => shownTimes(screen, screen.Editor.Problem!) == 1);
            AddAssert("in place of the summary", () => shownTimes(screen, "Stream · 5 BPM · 128 notes · alternate") == 0);
            AddAssert("refused", () => screen.StartDrill(new StreamDrill { Bpm = 5, Notes = 128 }) == screen.Editor.Problem);
            AddAssert("still said once", () => shownTimes(screen, screen.Editor.Problem!) == 1);
            AddStep("back to a playable drill", () => screen.Editor.Load(new StreamDrill { Bpm = 180, Notes = 128 }));

            foreach (var type in DrillCatalogue.TYPES)
            {
                // A map's section has to be chosen first; that's what stops it, before input's even checked.
                string why = type.IsChosen ? "Choose a map" : "Precise input";
                AddAssert($"{type.Name} refused", () => screen.StartDrill(type.Default)?.Contains(why) == true);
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

        [Test]
        public void TestGhostReadoutDuringASpeedTest()
        {
            DrillPlayer player = null!;
            var queue = new System.Collections.Generic.List<TimedInputEvent>();
            var spec = new SpeedTestDrill { Taps = 20 };

            AddStep("race a run of 20 taps a second", () =>
            {
                var chart = spec.Generate();
                var taps = Enumerable.Range(0, 20).Select(i => new DrillTap(i * 50_000_000L, (TapKey)(i % 2)));
                var best = new DrillRun(spec, 8, new[] { new DrillSetRun(0, chart, DrillJudge.Replay(chart, new HitWindows(8), taps)) }, true);
                var pump = new TimedInputPump(new ListSource(queue));

                Child = new TestDependencies((typeof(TimedInputPump), pump), (typeof(MetronomeHost), new MetronomeHost()))
                {
                    RelativeSizeAxes = Axes.Both,
                    Children = new Drawable[] { pump, player = new DrillPlayer(spec, DrillSettings.DEFAULT with { HitSounds = false }) { Ghost = new Ghost(best, "your best") } },
                };
            });
            AddUntilStep("started", () => player.IsLoaded && player.Start() == null);
            AddStep("tap twice", () =>
            {
                long now = Core.Timing.Clock.Now;
                lock (queue)
                {
                    queue.Add(new TimedInputEvent(now, 1, InputKind.KeyDown, 0x5A, 0x2C));
                    queue.Add(new TimedInputEvent(now + 1, 1, InputKind.KeyUp, 0x5A, 0x2C));
                    queue.Add(new TimedInputEvent(now + 2, 1, InputKind.KeyDown, 0x58, 0x2D));
                }
            });
            AddUntilStep("race shown", () => player.GhostReadout?.Contains("taps · you", System.StringComparison.Ordinal) == true);
            AddStep("stop", () => player.Stop());
        }

        private sealed class ListSource : ITimedInputSource
        {
            private readonly System.Collections.Generic.List<TimedInputEvent> queue;

            public ListSource(System.Collections.Generic.List<TimedInputEvent> queue)
            {
                this.queue = queue;
            }

            public void Drain(System.Collections.Generic.List<TimedInputEvent> into)
            {
                lock (queue)
                {
                    into.AddRange(queue);
                    queue.Clear();
                }
            }

            public TimedInputStats Stats => default;
        }

        [Test]
        public void TestRacingYourBest()
        {
            DrillsScreen screen = null!;
            TempDatabase temp = null!;
            var spec = new StreamDrill { Bpm = 120, Notes = 32 };

            AddStep("a best run", () =>
            {
                temp = new TempDatabase();
                var runs = new RunStore(temp.Database);
                runs.Save(RunStoreTest.Played(spec with { Seed = 9 }, errorMs: 20), null);
                runs.Save(RunStoreTest.Played(spec with { Seed = 8 }, errorMs: 5), null); // the best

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
            AddStep("set up that drill", () => screen.Editor.Load(spec));
            AddAssert("off by default", () => screen.NextGhost == null);
            AddStep("race your best", () => screen.RaceBest = true);
            AddAssert("the best run", () => screen.NextGhost is { Label: "your best" } g && g.Run.Spec.Seed == 8);
            AddStep("another drill", () => screen.Editor.Load(spec with { Bpm = 130 }));
            AddAssert("no best to race", () => screen.NextGhost == null);
            AddStep("clean up", () =>
            {
                Child = new osu.Framework.Graphics.Containers.Container();
                temp.Dispose();
            });
        }

        [TestCase(20, "{a}", true, 120)] // reliable, on the same output: used
        [TestCase(200, "{a}", false, 120)] // nearly half a beat at 120 BPM: not reliable
        [TestCase(250, "{a}", true, 60)] // wireless headphones, measured at 60 BPM: used
        [TestCase(20, "{b}", false, 120)] // measured on another output
        public void TestOffsetIsOnlyUsedWhenItApplies(double meanMs, string outputId, bool used, double bpm)
        {
            DrillsScreen screen = null!;
            TempDatabase temp = null!;

            AddStep("show drills after an offset test", () =>
            {
                temp = new TempDatabase();
                var profiles = new ProfileStore(temp.Database);
                profiles.Save(profiles.Current(), TempDatabase.Finished(Core.Scoring.OffsetTestMode.Audio, meanMs, bpm), new AudioDeviceIdentity("{a}", "Headphones"));
                var monitor = new AudioOutputMonitor(poll: false);
                monitor.Current.Value = new AudioDeviceIdentity(outputId, outputId == "{a}" ? "Headphones" : "Speakers");

                Child = new TestDependencies(
                    (typeof(TimedInputPump), new TimedInputPump(NullTimedInputSource.INSTANCE)),
                    (typeof(MetronomeHost), new MetronomeHost()),
                    (typeof(ProfileStore), profiles),
                    (typeof(AudioOutputMonitor), monitor))
                {
                    RelativeSizeAxes = Axes.Both,
                    Children = new Drawable[] { monitor, new ScreenStack(screen = new DrillsScreen()) { RelativeSizeAxes = Axes.Both } },
                };
            });
            AddUntilStep("loaded", () => screen.IsLoaded);
            AddAssert(used ? "used" : "not used", () => used ? System.Math.Abs(screen.OffsetNanos / 1e6 - meanMs) < 1.5 : screen.OffsetNanos == 0);

            if (used)
            {
                AddStep("turn it off", () => screen.UseOffset = false);
                AddAssert("not used", () => screen.OffsetNanos == 0);
            }

            AddStep("clean up", () =>
            {
                Child = new osu.Framework.Graphics.Containers.Container();
                temp.Dispose();
            });
        }

        /// <summary>How many times <paramref name="line"/> is on screen: the text and every container up to the root shown.</summary>
        private static int shownTimes(Drawable root, string line) => root.ChildrenOfType<SpriteText>().Count(t =>
        {
            if (t.Text.ToString() != line)
                return false;
            for (Drawable? d = t; d != null && d != root; d = d.Parent)
            {
                if (d.Alpha <= 0)
                    return false;
            }
            return true;
        });

        private static string text(Drawable root) =>
            "| " + string.Join(" | ", root.ChildrenOfType<SpriteText>().Where(t => t.Alpha > 0).Select(t => t.Text.ToString())) + " |";
    }
}
