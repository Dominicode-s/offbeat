using System;
using System.Linq;
using NUnit.Framework;
using Offbeat.Core.Drills;
using Offbeat.Core.Input;
using Offbeat.Game.Audio;
using Offbeat.Game.Input;
using Offbeat.Game.Online;
using Offbeat.Game.Screens;
using Offbeat.Game.Store;
using Offbeat.Game.Tests.Online;
using Offbeat.Game.Tests.Store;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Sprites;
using osu.Framework.Screens;
using osu.Framework.Testing;

namespace Offbeat.Game.Tests.Visual
{
    [TestFixture]
    public partial class TestSceneLeaderboards : OffbeatTestScene
    {
        private const string key = "Offbeat session (offbeat.test)";

        private TempDatabase? temp;
        private FakeServer server = null!;
        private Account account = null!;
        private Submissions submissions = null!;

        private void setUp(Func<OffbeatScreen> screen) => AddStep("set up", () =>
        {
            temp?.Dispose();
            temp = new TempDatabase();
            temp.Database.SetSetting(Account.SERVER_SETTING, "https://offbeat.test/");
            server = new FakeServer();
            var credentials = new MemoryCredentialStore();
            credentials.Write(key, "session-token");

            account = new Account(credentials, uri => new OnlineApi(uri, server));
            submissions = new Submissions(uri => new OnlineApi(uri, server));
            Child = new TestDependencies(
                (typeof(LocalDatabase), temp.Database), (typeof(Account), account), (typeof(Submissions), submissions),
                (typeof(RunStore), new RunStore(temp.Database)), (typeof(TimedInputPump), new TimedInputPump(NullTimedInputSource.INSTANCE)),
                (typeof(MetronomeHost), new MetronomeHost()))
            {
                RelativeSizeAxes = Axes.Both,
                Children = new Drawable[] { account, submissions, new ScreenStack(screen()) { RelativeSizeAxes = Axes.Both } },
            };
        });

        [Test]
        public void TestBoardWithYourPlacePinned()
        {
            LeaderboardsScreen screen = null!;
            setUp(() => screen = new LeaderboardsScreen { Api = uri => new OnlineApi(uri, server) });
            AddUntilStep("board shown", () => screen.Board != null);
            AddStep("the stream's board", () => screen.Show(submissions.RankedAsync().GetAwaiter().GetResult().Single(d => d.Id == 3)));
            AddUntilStep("its board", () => screen.Board?.DrillId == 3);
            AddAssert("the ranked drill", () => screen.Drill?.Id == 3);
            AddAssert("rows and your place", () =>
            {
                string text = string.Join(" | ", screen.ChildrenOfType<SpriteText>().Select(t => t.Text.ToString()));
                return text.Contains("best", StringComparison.Ordinal) && text.Contains("second", StringComparison.Ordinal)
                       && text.Contains("| 120 |", StringComparison.Ordinal) && text.Contains("peppy", StringComparison.Ordinal)
                       && text.Contains("120 players worldwide", StringComparison.Ordinal);
            });
            AddStep("follow the leader", () =>
            {
                var follow = screen.ChildrenOfType<SpriteText>().First(t => t.Text.ToString() == "Follow");
                InputManager.MoveMouseTo(follow);
                InputManager.Click(osuTK.Input.MouseButton.Left);
            });
            AddUntilStep("followed", () => server.Following.Contains(1));
            AddStep("play it", () =>
            {
                var play = screen.ChildrenOfType<SpriteText>().First(t => t.Text.ToString() == "Play this drill");
                InputManager.MoveMouseTo(play);
                InputManager.Click(osuTK.Input.MouseButton.Left);
            });
            AddAssert("handed to the Drills screen", () => submissions.PlayRequest?.Id == 3);
        }

        [Test]
        public void TestChallengeComesFirst()
        {
            LeaderboardsScreen screen = null!;
            setUp(() => screen = new LeaderboardsScreen { Api = uri => new OnlineApi(uri, server) });
            AddUntilStep("loaded", () => screen.WeeklyChallenge != null && screen.Drill != null);
            AddAssert("shown first", () => screen.Drill!.Id == 5);
            AddAssert("says when it ends", () => screen.ChildrenOfType<SpriteText>().Any(t => t.Text.ToString().Contains("ends in 3 days", StringComparison.Ordinal)));
            AddAssert("labelled", () => screen.ChildrenOfType<SpriteText>().Any(t => t.Text.ToString() == "This week's challenge"));
        }

        [TestCase(80, "ends in 3 days")]
        [TestCase(30, "ends in 30 hours")]
        [TestCase(1, "ends within the next two hours")]
        [TestCase(-1, "ended")]
        public void TestEndsIn(int hours, string expected)
        {
            var now = DateTimeOffset.UnixEpoch;
            Assert.That(LeaderboardsScreen.EndsIn(now.AddHours(hours), now), Is.EqualTo(expected));
        }

        [Test]
        public void TestScopeIsAsked()
        {
            LeaderboardsScreen screen = null!;
            setUp(() => screen = new LeaderboardsScreen { Api = uri => new OnlineApi(uri, server) });
            AddUntilStep("board shown", () => screen.Board != null);
            AddStep("country", () =>
            {
                var tab = screen.ChildrenOfType<SpriteText>().First(t => t.Text.ToString() == "Country");
                InputManager.MoveMouseTo(tab);
                InputManager.Click(osuTK.Input.MouseButton.Left);
            });
            AddUntilStep("asked for it", () => server.LastBoardQuery?.Contains("scope=country", StringComparison.Ordinal) == true);
        }

        [Test]
        public void TestRankedDrillIsPlayedExactly()
        {
            DrillsScreen screen = null!;
            RankedDrillInfo drill = null!;

            setUp(() => screen = new DrillsScreen());
            AddUntilStep("loaded", () => screen.IsLoaded);
            AddStep("from the leaderboard", () =>
            {
                drill = submissions.RankedAsync().GetAwaiter().GetResult().Single();
                screen.PlayRanked(drill);
            });
            AddAssert("ranked", () => screen.Ranked == drill);
            AddAssert("its notes", () => screen.Editor.Spec == (FakeServer.RANKED with { Seed = 0 }));
            AddStep("change the tempo", () => screen.Editor.ChildrenOfType<Graphics.NumberStepper>().First().Current += 5);
            AddAssert("practice now", () => screen.Ranked == null);
        }

        [Test]
        public void TestRacingALeaderboardRun()
        {
            LeaderboardsScreen board = null!;
            setUp(() => board = new LeaderboardsScreen { Api = uri => new OnlineApi(uri, server) });
            AddUntilStep("loaded", () => board.Board != null);
            AddStep("race the second", () => board.ChildrenOfType<Graphics.OffbeatButton>().Where(b => b.Text == "Race").ElementAt(1).TriggerClick());
            AddAssert("handed over with the run", () => submissions.PlayRequest?.Id == board.Drill!.Id && submissions.GhostRequest == (11, "second"));
        }

        [Test]
        public void TestRankedDrillWithAGhost()
        {
            DrillsScreen screen = null!;
            RankedDrillInfo drill = null!;

            setUp(() => screen = new DrillsScreen());
            AddUntilStep("loaded", () => screen.IsLoaded);
            AddStep("race a run from the leaderboard", () =>
            {
                drill = submissions.RankedAsync().GetAwaiter().GetResult().Single();
                screen.PlayRanked(drill);
                screen.RaceRun(drill, 11, "second");
            });
            AddUntilStep("its run is the ghost", () => screen.NextGhost is { Label: "second" } g && g.Final(0)!.Value.Accuracy == 1);
            AddStep("change the tempo", () => screen.Editor.ChildrenOfType<Graphics.NumberStepper>().First().Current += 5);
            AddAssert("no longer that drill, so no ghost", () => screen.NextGhost == null);
        }

        protected override void Dispose(bool isDisposing)
        {
            base.Dispose(isDisposing);
            temp?.Dispose();
        }
    }
}
