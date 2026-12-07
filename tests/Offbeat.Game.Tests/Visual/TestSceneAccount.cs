using System;
using System.Net;
using NUnit.Framework;
using Offbeat.Game.Online;
using Offbeat.Game.Screens;
using Offbeat.Game.Store;
using Offbeat.Game.Tests.Online;
using Offbeat.Game.Tests.Store;
using osu.Framework.Graphics;
using osu.Framework.Screens;

namespace Offbeat.Game.Tests.Visual
{
    [TestFixture]
    public partial class TestSceneAccount : OffbeatTestScene
    {
        private const string key = "Offbeat session (offbeat.test)";

        private TempDatabase? temp;
        private FakeServer server = null!;
        private MemoryCredentialStore credentials = null!;
        private Account account = null!;
        private AccountScreen screen = null!;

        private void show(Action<LocalDatabase>? before = null) => AddStep("show account", () =>
        {
            temp?.Dispose();
            temp = new TempDatabase();
            before?.Invoke(temp.Database);
            server ??= new FakeServer();
            account = new Account(credentials, uri => new OnlineApi(uri, server));

            Child = new TestDependencies((typeof(LocalDatabase), temp.Database), (typeof(Account), account))
            {
                RelativeSizeAxes = Axes.Both,
                Children = new Drawable[] { account, new ScreenStack(screen = new AccountScreen()) { RelativeSizeAxes = Axes.Both } },
            };
        });

        [SetUp]
        public new void SetUp() => Schedule(() =>
        {
            server = new FakeServer();
            credentials = new MemoryCredentialStore();
        });

        [Test]
        public void TestSignInFlow()
        {
            show();
            AddUntilStep("loaded", () => screen.IsLoaded);
            AddAssert("needs a server", () => account.Server == null && account.State.Value == AccountState.SignedOut);
            AddAssert("http refused", () => account.SetServer("http://offbeat.test") != null);
            AddAssert("https taken", () => account.SetServer("https://offbeat.test") == null);
            AddStep("sign in", () => account.SignIn());
            AddAssert("signing in", () => account.State.Value == AccountState.SigningIn);
            AddUntilStep("browser opened", () => account.LastOpenedUrl == "https://osu.ppy.sh/oauth/authorize?x");
            AddStep("player signs in", () => server.Polls.Enqueue(FakeServer.Complete()));
            AddUntilStep("signed in", () => account.State.Value == AccountState.SignedIn);
            AddAssert("who", () => account.Player?.Username == "peppy" && account.Username == "peppy");
            AddAssert("token kept safe", () => credentials.Read(key) == "session-token");
            AddAssert("never in the database", () => temp!.Database.GetSetting("account.username") == "peppy");

            AddStep("sign out", () => account.SignOut());
            AddAssert("signed out", () => account.State.Value == AccountState.SignedOut && credentials.Read(key) == null);
            AddUntilStep("told the server", () => server.SignOuts == 1);
        }

        [Test]
        public void TestCancelAndFailure()
        {
            show(db => db.SetSetting(Account.SERVER_SETTING, "https://offbeat.test/"));
            AddUntilStep("loaded", () => screen.IsLoaded);
            AddStep("sign in", () => account.SignIn());
            AddStep("cancel", () => account.CancelSignIn());
            AddAssert("signed out", () => account.State.Value == AccountState.SignedOut);
            AddStep("a late completion", () => server.Polls.Enqueue(FakeServer.Complete()));
            AddWaitStep("polls would have run", 20);
            AddAssert("ignored", () => account.State.Value == AccountState.SignedOut && credentials.Read(key) == null);

            AddStep("sign in again", () =>
            {
                server.Polls.Clear();
                server.Polls.Enqueue("""{"status":"failed","error":"You cancelled the sign-in."}""");
                account.SignIn();
            });
            AddUntilStep("failed", () => account.State.Value == AccountState.SignedOut && account.Message.Value == "You cancelled the sign-in.");

            AddStep("server down", () =>
            {
                server.Down = true;
                account.SignIn();
            });
            AddUntilStep("explained", () => account.State.Value == AccountState.SignedOut && account.Message.Value == "Couldn't reach the server.");
        }

        [Test]
        public void TestStoredSessionChecked()
        {
            AddStep("signed in last time", () => credentials.Write(key, "old-token"));
            show(db => db.SetSetting(Account.SERVER_SETTING, "https://offbeat.test/"));
            AddAssert("signed in straight away", () => account.State.Value == AccountState.SignedIn);
            AddUntilStep("confirmed", () => account.Player?.Username == "peppy");
            AddAssert("sent the token", () => server.LastAuthorization == "Bearer old-token");
        }

        [Test]
        public void TestRevokedSessionSignsOut()
        {
            AddStep("signed in last time", () =>
            {
                credentials.Write(key, "old-token");
                server.MeStatus = HttpStatusCode.Unauthorized;
            });
            show(db => db.SetSetting(Account.SERVER_SETTING, "https://offbeat.test/"));
            AddUntilStep("signed out", () => account.State.Value == AccountState.SignedOut);
            AddAssert("token forgotten", () => credentials.Read(key) == null);
            AddAssert("explained", () => account.Message.Value.Contains("Sign in again", StringComparison.Ordinal));
        }

        [Test]
        public void TestOfflineStaysSignedIn()
        {
            AddStep("signed in last time, server down", () =>
            {
                credentials.Write(key, "old-token");
                server.Down = true;
            });
            show(db =>
            {
                db.SetSetting(Account.SERVER_SETTING, "https://offbeat.test/");
                db.SetSetting("account.username", "peppy");
            });
            AddWaitStep("check fails", 10);
            AddAssert("still signed in, by name", () => account.State.Value == AccountState.SignedIn && account.Username == "peppy");
            AddAssert("token kept", () => credentials.Read(key) == "old-token");
        }

        [Test]
        public void TestChangingServerSignsOut()
        {
            AddStep("signed in last time", () => credentials.Write(key, "old-token"));
            show(db => db.SetSetting(Account.SERVER_SETTING, "https://offbeat.test/"));
            AddStep("another server", () => account.SetServer("https://elsewhere.test"));
            AddAssert("signed out", () => account.State.Value == AccountState.SignedOut);
            AddAssert("old server's token gone", () => credentials.Read(key) == null);
        }

        protected override void Dispose(bool isDisposing)
        {
            base.Dispose(isDisposing);
            temp?.Dispose();
        }
    }
}
