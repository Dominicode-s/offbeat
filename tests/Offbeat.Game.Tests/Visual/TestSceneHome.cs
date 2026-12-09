using System.Linq;
using NUnit.Framework;
using Offbeat.Core.Input;
using Offbeat.Core.Scoring;
using Offbeat.Game.Audio;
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
    /// <summary>Home: the way in to each part, and what it shows once there's something to show.</summary>
    [TestFixture]
    public partial class TestSceneHome : OffbeatTestScene
    {
        private TempDatabase? temp;
        private ProfileStore profiles = null!;
        private PlanStore plans = null!;
        private RunStore runs = null!;
        private HomeScreen screen = null!;

        [SetUpSteps]
        public void SetUpSteps()
        {
            AddStep("fresh database", () =>
            {
                temp?.Dispose();
                temp = new TempDatabase();
                profiles = new ProfileStore(temp.Database);
                plans = new PlanStore(temp.Database);
                runs = new RunStore(temp.Database);
            });
        }

        [Test]
        public void TestNothingYet()
        {
            show();
            AddAssert("getting started", () => screen.GettingStarted is { DoneCount: 0 } g && g.IsPresent);
            AddAssert("the offset first, as the main action", () => button("Find your offset") is { IsPresent: true } b && b.IsPrimary);
            AddAssert("then a drill and a plan", () => button("Play a drill")?.IsPresent == true && button("Pick a plan")?.IsPresent == true);
            AddAssert("no empty overview alongside", () => !text().Contains("| Practice |") && !text().Contains("| Streak |") && !text().Contains("| Training |"));
        }

        [Test]
        public void TestHidingGettingStarted()
        {
            show();
            AddStep("press Hide this", () => button("Hide this")!.TriggerClick());
            AddUntilStep("the overview takes its place", () => screen.GettingStarted == null && text().Contains("| Practice |") && button("Find your offset")?.IsPresent == true);
            AddAssert("remembered", () => temp!.Database.GetSetting(Home.GettingStarted.HIDDEN_SETTING) == "1");
            show();
            AddAssert("gone for good", () => screen.GettingStarted == null);
        }

        [Test]
        public void TestPartlyDone()
        {
            AddStep("measure", () => profiles.Save(profiles.Current(), TempDatabase.Finished(OffsetTestMode.Audio, 20), null));
            show();
            AddAssert("one of three", () => screen.GettingStarted?.DoneCount == 1);
            AddAssert("a drill is next", () => button("Play a drill") is { IsPresent: true, IsPrimary: true });
            AddAssert("the offset shows in the overview", () => text().Contains("| −35 ms |") && button("Test again")?.IsPresent == true);
            AddAssert("one main action", () => screen.ChildrenOfType<OffbeatButton>().Count(b => b.IsPresent && b.IsPrimary) == 1);
        }

        [Test]
        public void TestAVisualResultIsNotAnOffset()
        {
            AddStep("measure visually", () => profiles.Save(profiles.Current(), TempDatabase.Finished(OffsetTestMode.Visual, 20), null));
            show();
            AddAssert("still to do", () => screen.GettingStarted?.DoneCount == 0 && button("Find your offset")?.IsPrimary == true);
        }

        [Test]
        public void TestGettingStartedGoesWhenDone()
        {
            AddStep("do everything", () =>
            {
                profiles.Save(profiles.Current(), TempDatabase.Finished(OffsetTestMode.Audio, 20), null);
                runs.Save(Store.RunStoreTest.Played(new Core.Drills.StreamDrill { Bpm = 180, Notes = 32 }), null);
                plans.ActiveKey = plans.All()[0].Key;
            });
            show();
            AddAssert("no checklist", () => screen.GettingStarted == null);
        }

        [Test]
        public void TestShowsTheOffset()
        {
            AddStep("measure", () => profiles.Save(profiles.Current(), TempDatabase.Finished(OffsetTestMode.Audio, 20), new AudioDeviceIdentity("{a}", "Headphones")));
            show();

            // 20 ms late, less osu!'s 15 ms Windows correction: −35 ms to set.
            AddAssert("the offset to set", () => text().Contains("| −35 ms |"));
            AddAssert("where it was measured", () => screen.ChildrenOfType<Paragraph>().Any(p => p.Text.EndsWith(" on Headphones.", System.StringComparison.Ordinal)));
            AddAssert("offers a re-test", () => button("Test again")?.IsPresent == true);
        }

        [Test]
        public void TestShowsThePlanStreakAndLastDrill()
        {
            AddStep("follow a plan and play", () =>
            {
                plans.ActiveKey = plans.All()[0].Key;
                runs.Save(Store.RunStoreTest.Played(new Core.Drills.StreamDrill { Bpm = 180, Notes = 32 }), null);
            });
            show();

            AddAssert("the plan", () => text().Contains($"| {plans.All()[0].Plan.Name} |"));
            AddAssert("its next session", () => screen.ChildrenOfType<Paragraph>().Any(p => p.Text.StartsWith($"Next: {plans.All()[0].Plan.Sessions[0].Name}, session 1 of ", System.StringComparison.Ordinal)));
            AddAssert("offers it", () => button("Go to session")?.IsPresent == true);
            AddAssert("a day's streak", () => text().Contains("| 1 day |"));
            AddAssert("the last drill", () => text().Contains("| Stream · 180 BPM · 32 notes · alternate |"));
        }

        [Test]
        public void TestWorksWithAnOldDatabase()
        {
            AddStep("old database", () =>
            {
                temp?.Dispose();
                temp = new TempDatabase(path => LocalDatabase.Open(path, Migrations.ALL[..1]));
                profiles = new ProfileStore(temp.Database);
                plans = new PlanStore(temp.Database);
                runs = new RunStore(temp.Database);
            });
            show();
            AddAssert("still offers the way in", () => button("Find your offset")?.IsPresent == true && button("Play a drill")?.IsPresent == true);
        }

        private void show()
        {
            AddStep("show home", () =>
            {
                Child = new TestDependencies(
                    (typeof(TimedInputPump), new TimedInputPump(NullTimedInputSource.INSTANCE)),
                    (typeof(MetronomeHost), new MetronomeHost()),
                    (typeof(LocalDatabase), temp!.Database),
                    (typeof(ProfileStore), profiles),
                    (typeof(PlanStore), plans),
                    (typeof(RunStore), runs))
                {
                    RelativeSizeAxes = Axes.Both,
                    Child = new ScreenStack(screen = new HomeScreen()) { RelativeSizeAxes = Axes.Both },
                };
            });
            AddUntilStep("loaded", () => screen.IsLoaded);
        }

        private OffbeatButton? button(string text) => screen.ChildrenOfType<OffbeatButton>().FirstOrDefault(b => b.Text == text);

        private string text() => "| " + string.Join(" | ", screen.ChildrenOfType<SpriteText>().Where(t => t.IsPresent).Select(t => t.Text.ToString())) + " |";

        protected override void Dispose(bool isDisposing)
        {
            base.Dispose(isDisposing);
            temp?.Dispose();
        }
    }
}
