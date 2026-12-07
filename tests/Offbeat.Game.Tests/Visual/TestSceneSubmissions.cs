using System.Net;
using NUnit.Framework;
using Offbeat.Core.Drills;
using Offbeat.Game.Online;
using Offbeat.Game.Store;
using Offbeat.Game.Tests.Online;
using Offbeat.Game.Tests.Store;
using osu.Framework.Graphics;

namespace Offbeat.Game.Tests.Visual
{
    [TestFixture]
    public partial class TestSceneSubmissions : OffbeatTestScene
    {
        private const string key = "Offbeat session (offbeat.test)";

        private TempDatabase? temp;
        private FakeServer server = null!;
        private MemoryCredentialStore credentials = null!;
        private Account account = null!;
        private Submissions submissions = null!;
        private RunStore runs = null!;
        private string? report;

        private void show(bool signedIn = true) => AddStep("set up", () =>
        {
            temp?.Dispose();
            temp = new TempDatabase();
            temp.Database.SetSetting(Account.SERVER_SETTING, "https://offbeat.test/");
            runs = new RunStore(temp.Database);
            server = new FakeServer();
            credentials = new MemoryCredentialStore();
            if (signedIn)
                credentials.Write(key, "session-token");
            report = null;

            account = new Account(credentials, uri => new OnlineApi(uri, server));
            submissions = new Submissions(uri => new OnlineApi(uri, server));
            Child = new TestDependencies((typeof(LocalDatabase), temp.Database), (typeof(Account), account), (typeof(RunStore), runs))
            {
                RelativeSizeAxes = Axes.Both,
                Children = new Drawable[] { account, submissions },
            };
        });

        private StoredRun save(DrillSpec spec, double od = 8) => runs.Save(RunStoreTest.Played(spec, od: od), null);

        [Test]
        public void TestRankedRunIsSent()
        {
            StoredRun run = null!;
            show();
            AddStep("finish the ranked drill", () => submissions.Submit(run = save(FakeServer.RANKED), r => report = r));
            AddUntilStep("sent", () => report == "Sent to the leaderboard.");
            AddAssert("once", () => server.Submitted == 1);
            AddAssert("recorded", () => runs.Submission(run.Id) == "ok");
        }

        [Test]
        public void TestOtherRunsArentSent()
        {
            show();
            AddStep("another seed", () => submissions.Submit(save(FakeServer.RANKED with { Seed = 5 }), r => report = r));
            AddStep("another OD", () => submissions.Submit(save(FakeServer.RANKED, od: 9), r => report = r));
            AddWaitStep("give it time", 10);
            AddAssert("nothing sent or said", () => server.Submitted == 0 && report == null);
        }

        [Test]
        public void TestSignedOutGetsAHint()
        {
            show(signedIn: false);
            AddStep("finish the ranked drill", () => submissions.Submit(save(FakeServer.RANKED), r => report = r));
            AddUntilStep("hint", () => report?.Contains("sign in", System.StringComparison.Ordinal) == true);
            AddAssert("nothing sent", () => server.Submitted == 0);
        }

        [Test]
        public void TestOfflineRunsAreSentLater()
        {
            StoredRun run = null!;
            show();
            AddUntilStep("signed in", () => account.State.Value == AccountState.SignedIn);
            AddStep("offline from the start, finish", () =>
            {
                server.Down = true;
                submissions.Submit(run = save(FakeServer.RANKED), r => report = r);
            });
            AddUntilStep("kept to check later", () => runs.Submission(run.Id) == "unchecked");
            AddStep("an unranked run too", () => submissions.Submit(save(FakeServer.RANKED with { Seed = 9 }), _ => { }));
            AddStep("back online", () =>
            {
                server.Down = false;
                submissions.RetryPending();
            });
            AddUntilStep("matched and sent", () => runs.Submission(run.Id) == "ok");
            AddAssert("only the ranked one", () => server.Submitted == 1);
        }

        [Test]
        public void TestDuplicatesAndRefusals()
        {
            StoredRun first = null!, second = null!;
            show();
            AddStep("already there", () =>
            {
                server.RunsStatus = HttpStatusCode.Conflict;
                submissions.Submit(first = save(FakeServer.RANKED), r => report = r);
            });
            AddUntilStep("said so", () => report == "Already on the leaderboard." && runs.Submission(first.Id) == "duplicate");
            AddStep("too old a client", () =>
            {
                server.RunsStatus = HttpStatusCode.UpgradeRequired;
                submissions.Submit(second = save(FakeServer.RANKED), r => report = r);
            });
            AddUntilStep("said so", () => report?.Contains("too old", System.StringComparison.Ordinal) == true);
            AddAssert("not retried", () => runs.Submission(second.Id)!.StartsWith("error", System.StringComparison.Ordinal));
        }

        [Test]
        public void TestRejectedRunsAreFinal()
        {
            StoredRun run = null!;
            show();
            AddStep("a run the server refuses", () =>
            {
                server.RunsStatus = HttpStatusCode.BadRequest;
                submissions.Submit(run = save(FakeServer.RANKED), r => report = r);
            });
            AddUntilStep("its reason shown", () => report == "Nothing was played.");
            AddAssert("not retried", () => runs.Submission(run.Id) == "error: Nothing was played.");
            AddStep("retry what's waiting", () => submissions.RetryPending());
            AddWaitStep("give it time", 10);
            AddAssert("not sent again", () => server.Submitted == 1);
        }

        [Test]
        public void TestFlaggedRunsAreExplained()
        {
            show();
            AddStep("a suspicious run", () =>
            {
                server.RunStatus = "flagged";
                submissions.Submit(save(FakeServer.RANKED), r => report = r);
            });
            AddUntilStep("explained", () => report?.Contains("review", System.StringComparison.Ordinal) == true);
        }

        protected override void Dispose(bool isDisposing)
        {
            base.Dispose(isDisposing);
            temp?.Dispose();
        }
    }
}
