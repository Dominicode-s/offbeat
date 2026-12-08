using System.Linq;
using NUnit.Framework;
using Offbeat.Core.Training;
using Offbeat.Game.Online;
using Offbeat.Game.Screens;
using Offbeat.Game.Store;
using Offbeat.Game.Tests.Online;
using Offbeat.Game.Tests.Store;
using osu.Framework.Graphics;
using osu.Framework.Screens;
using osu.Framework.Testing;

namespace Offbeat.Game.Tests.Visual
{
    [TestFixture]
    public partial class TestScenePlanSharing : OffbeatTestScene
    {
        private const string key = "Offbeat session (offbeat.test)";

        private TempDatabase? temp;
        private FakeServer server = null!;
        private PlanStore plans = null!;
        private TrainingScreen screen = null!;

        private void setUp(bool online) => AddStep("set up", () =>
        {
            temp?.Dispose();
            temp = new TempDatabase();
            if (online)
                temp.Database.SetSetting(Account.SERVER_SETTING, "https://offbeat.test/");
            server = new FakeServer();
            plans = new PlanStore(temp.Database);
            var credentials = new MemoryCredentialStore();
            credentials.Write(key, "session-token");
            var account = new Account(credentials, uri => new OnlineApi(uri, server));

            Child = new TestDependencies((typeof(LocalDatabase), temp.Database), (typeof(Account), account), (typeof(PlanStore), plans))
            {
                RelativeSizeAxes = Axes.Both,
                Children = new Drawable[]
                {
                    account,
                    new ScreenStack(screen = new TrainingScreen { Api = uri => new OnlineApi(uri, server) }) { RelativeSizeAxes = Axes.Both },
                },
            };
        });

        [Test]
        public void TestShareCodeRoundTrip()
        {
            setUp(online: false);
            AddUntilStep("loaded", () => screen.IsLoaded);
            AddStep("import a starter's share code", () => screen.Import(PlanShare.Encode(StarterPlans.ALL[1])));
            AddAssert("kept under a free name", () => screen.Selected is { IsStarter: false } s && s.Plan.Name == StarterPlans.ALL[1].Name + " (2)"
                                                         && s.Plan.Sessions.SequenceEqual(PlanShare.WithoutSeeds(StarterPlans.ALL[1]).Sessions));
            AddAssert("said so", () => screen.Message == $"Imported {StarterPlans.ALL[1].Name} (2).");
            AddStep("again", () => screen.Import(PlanShare.Encode(StarterPlans.ALL[1])));
            AddAssert("(3)", () => screen.Selected?.Plan.Name == StarterPlans.ALL[1].Name + " (3)");
        }

        [Test]
        public void TestBadCodesAreExplained()
        {
            setUp(online: false);
            AddUntilStep("loaded", () => screen.IsLoaded);
            AddStep("nothing", () => screen.Import("  "));
            AddAssert("asks for one", () => screen.Message.StartsWith("Paste a share code", System.StringComparison.Ordinal));
            AddStep("cut short", () => screen.Import(PlanShare.Encode(StarterPlans.ALL[0])[..30]));
            AddAssert("damaged", () => screen.Message.Contains("damaged"));
            AddStep("a published code, with no server", () => screen.Import("ABCD-2345"));
            AddAssert("explains", () => screen.Message.Contains("set one up under Account"));
            AddAssert("nothing imported", () => plans.All().Count == StarterPlans.ALL.Count);
        }

        [Test]
        public void TestPublishAndImportByCode()
        {
            setUp(online: true);
            AddUntilStep("loaded", () => screen.IsLoaded);
            AddStep("publish the first starter", () => screen.Publish(plans.All()[0]));
            AddUntilStep("published", () => screen.Message == "Published as ABCD-2345 (copied). Anyone can import it with that code.");
            AddAssert("the plan was sent", () => PlanJson.Deserialize(server.PublishedPlan!) == StarterPlans.ALL[0]);
            AddStep("import it by code", () => screen.Import("abcd 2345"));
            AddUntilStep("imported, with its author", () => screen.Message == $"Imported {StarterPlans.ALL[0].Name} (2) (by peppy).");
            AddStep("an unknown code", () => screen.Import("ZZZZ2345"));
            AddUntilStep("explained", () => screen.Message == "Couldn't fetch it: No plan has that code.");
        }

        [Test]
        public void TestFreeNames()
        {
            AddAssert("free as is", () => TrainingScreen.FreeName("Mine", _ => false) == "Mine");
            AddAssert("numbered", () => TrainingScreen.FreeName("Mine", n => n is "Mine" or "Mine (2)") == "Mine (3)");
            AddAssert("kept to 60", () => TrainingScreen.FreeName(new string('x', 60), n => n.Length == 60 && !n.Contains('(')) == new string('x', 56) + " (2)");
        }

        [TearDownSteps]
        public void TearDownSteps() => AddStep("clean up", () =>
        {
            Child = new osu.Framework.Graphics.Containers.Container();
            temp?.Dispose();
            temp = null;
        });
    }
}
