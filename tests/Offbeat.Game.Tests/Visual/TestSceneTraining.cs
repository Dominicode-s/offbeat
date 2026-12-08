using System.Linq;
using NUnit.Framework;
using Offbeat.Core.Drills;
using Offbeat.Core.Input;
using Offbeat.Core.Training;
using Offbeat.Game.Audio;
using Offbeat.Game.Graphics;
using Offbeat.Game.Input;
using Offbeat.Game.Reminders;
using Offbeat.Game.Screens;
using Offbeat.Game.Store;
using Offbeat.Game.Tests.Reminders;
using Offbeat.Game.Tests.Store;
using Offbeat.Game.Training;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Graphics.Sprites;
using osu.Framework.Screens;
using osu.Framework.Testing;

namespace Offbeat.Game.Tests.Visual
{
    [TestFixture]
    public partial class TestSceneTraining : OffbeatTestScene
    {
        private TempDatabase? temp;
        private PlanStore plans = null!;
        private RunStore runs = null!;
        private TrainingScreen screen = null!;
        private QueueSource input = null!;

        [SetUpSteps]
        public void SetUpSteps()
        {
            AddStep("show training", () =>
            {
                Child = new Container();
                temp?.Dispose();
                temp = new TempDatabase();
                plans = new PlanStore(temp.Database);
                runs = new RunStore(temp.Database);

                var pump = new TimedInputPump(input = new QueueSource());
                Child = new TestDependencies(
                    (typeof(TimedInputPump), pump),
                    (typeof(MetronomeHost), new MetronomeHost()),
                    (typeof(RunStore), runs),
                    (typeof(PlanStore), plans))
                {
                    RelativeSizeAxes = Axes.Both,
                    Children = new Drawable[] { pump, new ScreenStack(screen = new TrainingScreen()) { RelativeSizeAxes = Axes.Both } },
                };
            });
            AddUntilStep("loaded", () => screen.IsLoaded);
        }

        [Test]
        public void TestPlansListedAndFollowed()
        {
            AddAssert("asks to pick", () => text().Contains("Pick a plan to follow."));
            AddAssert("starter plans listed", () => StarterPlans.ALL.All(p => text().Contains(p.Name)));
            AddAssert("first selected", () => screen.Selected?.Plan == StarterPlans.ALL[0]);
            AddAssert("its first session shown", () => text().Contains("Next: " + StarterPlans.ALL[0].Sessions[0].Name));
            AddStep("follow it", () => button("Follow this plan").TriggerClick());
            AddAssert("followed", () => plans.ActiveKey == "starter:" + StarterPlans.ALL[0].Name);
            AddAssert("says where you are", () => text().Contains($"session 1 of {StarterPlans.ALL[0].Sessions.Count}"));
            AddAssert("offers to start", () => button("Start session 1").Alpha == 1);
        }

        [Test]
        public void TestPlayingASession()
        {
            followSpeedPlan();
            AddAssert("session 1 of 2", () => text().Contains("session 1 of 2, Day 1"));
            AddStep("start", () => screen.StartNext());
            AddUntilStep("playing", () => screen.Runner?.Player?.Judge != null);
            AddStep("stop the drill", () => screen.Runner!.Player!.Stop());
            AddUntilStep("stopped run kept", () => runs.Recent(5).Count == 1);
            AddStep("again", () => runnerButton("Again").TriggerClick());
            AddUntilStep("playing", () => screen.Runner?.Player?.Judge is { Taps.Count: 0 });
            AddStep("tap four times", () => input.Tap(4));
            AddUntilStep("finished run kept", () => runs.Recent(5).Count == 2 && runs.Recent(1)[0].Summary.Completed);
            AddStep("finish the session", () => runnerButton("Finish the session").TriggerClick());
            AddUntilStep("back to the plan", () => screen.Runner == null);
            AddAssert("recorded", () => plans.NextSession(plans.ActiveKey!) == 1);
            AddAssert("told", () => text().Contains("Session done."));
            AddAssert("on to session 2", () => text().Contains("session 2 of 2, Day 2"));
        }

        [Test]
        public void TestASessionOfStoppedRunsDoesntCount()
        {
            followSpeedPlan();
            AddStep("start", () => screen.StartNext());
            AddUntilStep("playing", () => screen.Runner?.Player?.Judge != null);
            AddStep("stop the drill", () => screen.Runner!.Player!.Stop());
            AddStep("finish anyway", () => runnerButton("Finish the session").TriggerClick());
            AddUntilStep("back to the plan", () => screen.Runner == null);
            AddAssert("not recorded", () => plans.NextSession(plans.ActiveKey!) == 0);
            AddAssert("told why", () => text().Contains("needs a finished run of every drill"));
        }

        [Test]
        public void TestLeavingDuringASessionUnlocksInput()
        {
            followSpeedPlan();
            AddStep("start", () => screen.StartNext());
            AddUntilStep("playing", () => screen.Runner?.Player?.Judge != null);
            AddStep("leave", () => screen.Exit());
            AddAssert("run stopped", () => screen.Runner?.Player?.Run is { Completed: false });
        }

        [Test]
        public void TestChangingSessionsRestartsProgress()
        {
            followSpeedPlan();
            AddStep("one session done", () => plans.RecordSession(plans.ActiveKey!, 0, 0, 0));
            AddStep("rename it", () => screen.OpenEditor(plans.Active));
            AddUntilStep("editor open", () => screen.Editor?.IsLoaded == true);
            AddStep("only the name changes", () =>
            {
                screen.Editor!.ChildrenOfType<OffbeatTextBox>().First().Text = "Still mine";
                screen.Editor!.Save();
            });
            AddUntilStep("closed", () => screen.Editor == null);
            AddAssert("progress kept", () => plans.NextSession(plans.ActiveKey!) == 1);
            AddStep("change it again", () => screen.OpenEditor(plans.Active));
            AddUntilStep("editor open", () => screen.Editor?.IsLoaded == true);
            AddStep("add a drill", () =>
            {
                screen.Editor!.AddItem(1, null);
                screen.Editor!.Save();
            });
            AddUntilStep("closed", () => screen.Editor == null);
            AddAssert("started again", () => plans.NextSession(plans.ActiveKey!) == 0);
        }

        [Test]
        public void TestStoppingASessionDoesntCountIt()
        {
            followSpeedPlan();
            AddStep("start", () => screen.StartNext());
            AddUntilStep("playing", () => screen.Runner?.Player?.Judge != null);
            AddStep("stop the drill", () => screen.Runner!.Player!.Stop());
            AddStep("stop the session", () => runnerButton("Stop the session").TriggerClick());
            AddUntilStep("back to the plan", () => screen.Runner == null);
            AddAssert("not recorded", () => plans.NextSession(plans.ActiveKey!) == 0);
            AddAssert("told", () => text().Contains("Session stopped."));
        }

        [Test]
        public void TestMakingAPlan()
        {
            AddStep("new plan", () => screen.OpenEditor(null));
            AddUntilStep("editor open", () => screen.Editor?.IsLoaded == true);
            AddStep("save it empty", () => screen.Editor!.Save());
            AddAssert("needs a name", () => screen.Editor!.Problem != null);
            AddStep("name it, add a drill", () =>
            {
                screen.Editor!.ChildrenOfType<OffbeatTextBox>().First().Text = "Evenings";
                screen.Editor!.AddItem(2, new PlanTarget(120, null));
            });
            AddStep("save", () => screen.Editor!.Save());
            AddUntilStep("closed", () => screen.Editor == null);
            AddAssert("stored", () => plans.All().Any(p => p.Plan.Name == "Evenings" && p.Plan.Sessions[0].Items[0] is { Sets: 2, Target.MaxUnstableRate: 120 }));
            AddAssert("selected", () => screen.Selected?.Plan.Name == "Evenings");
        }

        [Test]
        public void TestNamesThatAreTakenAreExplained()
        {
            AddStep("a plan", () => plans.Save(PlanStoreTest.Small("Taken")));
            AddStep("new plan", () => screen.OpenEditor(null));
            AddUntilStep("editor open", () => screen.Editor?.IsLoaded == true);
            AddStep("same name", () =>
            {
                screen.Editor!.ChildrenOfType<OffbeatTextBox>().First().Text = "taken";
                screen.Editor!.AddItem(1, null);
                screen.Editor!.Save();
            });
            AddAssert("still open, explained", () => screen.Editor != null && editorText().Contains("There's already a plan called \"taken\"."));
        }

        [Test]
        public void TestCopyingAStarter()
        {
            AddStep("copy the first", () => screen.OpenEditor(plans.All()[0]));
            AddUntilStep("editor open", () => screen.Editor?.IsLoaded == true);
            AddAssert("renamed copy", () => screen.Editor!.Plan.Name == StarterPlans.ALL[0].Name + " (mine)");
            AddStep("save", () => screen.Editor!.Save());
            AddUntilStep("closed", () => screen.Editor == null);
            AddAssert("a plan of my own", () => screen.Selected is { IsStarter: false } s && s.Plan.Sessions.SequenceEqual(StarterPlans.ALL[0].Sessions));
            AddStep("delete it", () => button("Delete it").TriggerClick());
            AddAssert("gone", () => plans.All().Count == StarterPlans.ALL.Count);
        }

        [Test]
        public void TestTempoAdjustsAsYouGo()
        {
            AddStep("a plan with a target, followed", () =>
            {
                var plan = new TrainingPlan("Streams", "With a target.", new[] { "Day 1", "Day 2" }.Select(name => new PlanSession(name, new[]
                {
                    new PlanItem(new StreamDrill { Bpm = 180, Notes = 32 }, 1, new PlanTarget(150, null)),
                })).ToArray());
                screen.Follow(plans.Save(plan));
            });
            AddAssert("off: as written", () => screen.Overload?.Current == false && text().Contains("Stream · 180 BPM"));
            AddStep("turn it on", () => screen.Overload!.Current = true);
            AddAssert("nothing to go on yet", () => !text().Contains("Tempo +") && text().Contains("Stream · 180 BPM"));
            AddStep("a session that met its target", () =>
            {
                System.Threading.Thread.Sleep(2);
                plans.RecordSession(plans.ActiveKey!, 0, 1, 1);
                screen.Select(plans.Active!);
            });
            AddAssert("faster", () => text().Contains("Tempo +5 BPM") && text().Contains("Stream · 185 BPM"));
            AddStep("start", () => screen.StartNext());
            AddAssert("played faster", () => runnerText().Contains("Stream · 185 BPM"));
        }

        [Test]
        public void TestNoTempoChoiceWithoutTargets()
        {
            followSpeedPlan();
            AddAssert("not offered", () => screen.Overload == null && !text().Contains("Adjust the tempo"));
        }

        [Test]
        public void TestReminderSettingsNeedATray()
        {
            AddAssert("no tray, no settings", () => screen.ReminderHour == null && !text().Contains("Daily reminder"));
            AddStep("with a tray", () =>
            {
                var reminders = new ReminderService(new FakeTray());
                screen.Exit();
                ((Container)Child).Add(new TestDependencies((typeof(ReminderService), reminders), (typeof(LocalDatabase), temp!.Database))
                {
                    RelativeSizeAxes = Axes.Both,
                    Children = new Drawable[] { reminders, new ScreenStack(screen = new TrainingScreen()) { RelativeSizeAxes = Axes.Both } },
                });
            });
            AddUntilStep("loaded", () => screen.IsLoaded);
            AddAssert("settings shown, off", () => screen.ReminderHour?.Current == -1 && screen.KeepInTray?.Current == false);
            AddStep("remind at 19:00, keep in the tray", () =>
            {
                screen.ReminderHour!.Current = 19;
                screen.KeepInTray!.Current = true;
            });
            AddAssert("saved", () => temp!.Database.GetSetting(ReminderService.HOUR_SETTING) == "19" && temp.Database.GetSetting(ReminderService.TRAY_SETTING) == "1");
        }

        /// <summary>A two-session plan of speed tests (they start without the audio clock, which tests don't have), followed.</summary>
        private void followSpeedPlan() => AddStep("a small plan, followed", () =>
        {
            var plan = new TrainingPlan("Mine", "Speed tests.", new[] { "Day 1", "Day 2" }.Select(name => new PlanSession(name, new[]
            {
                new PlanItem(new SpeedTestDrill { Taps = 4 }, 1, null),
            })).ToArray());
            screen.Follow(plans.Save(plan));
        });

        /// <summary>Precise as far as the player's concerned; taps when told to.</summary>
        private sealed class QueueSource : ITimedInputSource
        {
            private readonly System.Collections.Generic.List<TimedInputEvent> queue = new System.Collections.Generic.List<TimedInputEvent>();
            private long time = 1_000_000_000;

            /// <summary>Taps Z and X in turn, 100 ms apart.</summary>
            public void Tap(int count)
            {
                lock (queue)
                {
                    for (int i = 0; i < count; i++)
                    {
                        (ushort code, ushort scan) = i % 2 == 0 ? ((ushort)0x5A, (ushort)0x2C) : ((ushort)0x58, (ushort)0x2D);
                        queue.Add(new TimedInputEvent(time += 100_000_000, 0, InputKind.KeyDown, code, scan));
                        queue.Add(new TimedInputEvent(time + 30_000_000, 0, InputKind.KeyUp, code, scan));
                    }
                }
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

        [TearDownSteps]
        public void TearDownSteps() => AddStep("clean up", () =>
        {
            Child = new Container();
            temp?.Dispose();
            temp = null;
        });

        private OffbeatButton button(string label) => screen.ChildrenOfType<OffbeatButton>().First(b => b.Text == label && b.IsPresent);

        private OffbeatButton runnerButton(string label) => screen.Runner!.ChildrenOfType<OffbeatButton>().First(b => b.Text == label);

        private string text() => join(screen);

        private string runnerText() => join(screen.Runner!);

        private string editorText() => join(screen.Editor!);

        private static string join(Drawable d) => string.Join(" | ", d.ChildrenOfType<SpriteText>().Where(t => t.IsPresent).Select(t => t.Text.ToString()));
    }
}
