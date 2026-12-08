using System.Linq;
using NUnit.Framework;
using Offbeat.Core.Drills;
using Offbeat.Core.Input;
using Offbeat.Core.Training;
using Offbeat.Game.Audio;
using Offbeat.Game.Graphics;
using Offbeat.Game.Input;
using Offbeat.Game.Screens;
using Offbeat.Game.Store;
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

                Child = new TestDependencies(
                    (typeof(TimedInputPump), new TimedInputPump(new QuietSource())),
                    (typeof(MetronomeHost), new MetronomeHost()),
                    (typeof(RunStore), runs),
                    (typeof(PlanStore), plans))
                {
                    RelativeSizeAxes = Axes.Both,
                    Child = new ScreenStack(screen = new TrainingScreen()) { RelativeSizeAxes = Axes.Both },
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
            AddUntilStep("run kept", () => runs.Recent(5).Count == 1);
            AddAssert("target not met", () => runnerText().Contains("target not met"));
            AddStep("finish the session", () => runnerButton("Finish the session").TriggerClick());
            AddUntilStep("back to the plan", () => screen.Runner == null);
            AddAssert("recorded", () => plans.NextSession(plans.ActiveKey!) == 1);
            AddAssert("told how it went", () => text().Contains("Session done: 0 of 1 targets met."));
            AddAssert("on to session 2", () => text().Contains("session 2 of 2, Day 2"));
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

        /// <summary>A two-session plan of speed tests (they start without the audio clock, which tests don't have), followed.</summary>
        private void followSpeedPlan() => AddStep("a small plan, followed", () =>
        {
            var plan = new TrainingPlan("Mine", "Speed tests.", new[] { "Day 1", "Day 2" }.Select(name => new PlanSession(name, new[]
            {
                new PlanItem(new SpeedTestDrill { Taps = 50 }, 1, new PlanTarget(150, null)),
            })).ToArray());
            screen.Follow(plans.Save(plan));
        });

        /// <summary>Precise as far as the player's concerned, but with no taps.</summary>
        private sealed class QuietSource : ITimedInputSource
        {
            public void Drain(System.Collections.Generic.List<TimedInputEvent> into)
            {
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
