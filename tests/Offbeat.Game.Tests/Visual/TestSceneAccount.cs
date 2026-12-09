using System;
using System.Linq;
using System.Net;
using NUnit.Framework;
using Offbeat.Game.Graphics;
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
    public partial class TestSceneAccount : OffbeatTestScene
    {
        private const string key = "Offbeat session (offbeat.test)";

        private TempDatabase? temp;
        private FakeServer server = null!;
        private MemoryCredentialStore credentials = null!;
        private Account account = null!;
        private AccountScreen screen = null!;

        private void show(Action<LocalDatabase>? before = null, string? defaultServer = null) => AddStep("show account", () =>
        {
            temp?.Dispose();
            temp = new TempDatabase();
            before?.Invoke(temp.Database);
            server ??= new FakeServer();
            account = new Account(credentials, uri => new OnlineApi(uri, server)) { DefaultServer = defaultServer };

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
            string page = string.Empty;

            show();
            AddUntilStep("loaded", () => screen.IsLoaded);
            AddAssert("needs a server", () => account.Server == null && account.State.Value == AccountState.SignedOut);
            AddAssert("http refused", () => account.SetServer("http://offbeat.test") != null);
            AddAssert("https taken", () => account.SetServer("https://offbeat.test") == null);
            AddStep("sign in", () => account.SignIn());
            AddAssert("signing in", () => account.State.Value == AccountState.SigningIn);
            AddUntilStep("browser opened", () => account.LastOpenedUrl == "https://osu.ppy.sh/oauth/authorize?x");
            AddAssert("listening on loopback", () => server.Port > 1024);
            AddStep("browser comes back", () => page = server.BrowserReturnsAsync("code=" + FakeServer.CODE).GetAwaiter().GetResult());
            AddAssert("told the player", () => page.Contains("Signed in", StringComparison.Ordinal));
            AddUntilStep("signed in", () => account.State.Value == AccountState.SignedIn);
            AddAssert("who", () => account.Player?.Username == "peppy" && account.Username == "peppy");
            AddAssert("token kept safe", () => credentials.Read(key) == "session-token");

            AddStep("sign out", () => account.SignOut());
            AddAssert("signed out", () => account.State.Value == AccountState.SignedOut && credentials.Read(key) == null);
            AddUntilStep("told the server", () => server.SignOuts == 1);
        }

        [Test]
        public void TestDefaultServer()
        {
            show(defaultServer: "https://official.test/");
            AddUntilStep("loaded", () => screen.IsLoaded);
            AddAssert("used when none is set", () => account.Server == new Uri("https://official.test/"));
            AddAssert("shown in the box", () => screen.ChildrenOfType<OffbeatTextBox>().Any(b => b.Text == "https://official.test/"));

            show(db => db.SetSetting(Account.SERVER_SETTING, "https://mine.test/"), defaultServer: "https://official.test/");
            AddUntilStep("loaded", () => screen.IsLoaded);
            AddAssert("the player's own wins", () => account.Server == new Uri("https://mine.test/"));
        }

        [Test]
        public void TestFailures()
        {
            show(db => db.SetSetting(Account.SERVER_SETTING, "https://offbeat.test/"));
            AddUntilStep("loaded", () => screen.IsLoaded);

            AddStep("sign in", () => account.SignIn());
            AddUntilStep("waiting", () => server.Port != null && account.LastOpenedUrl != null);
            AddStep("cancelled in osu!", () => server.BrowserReturnsAsync("error=cancelled").GetAwaiter().GetResult());
            AddUntilStep("explained", () => account.State.Value == AccountState.SignedOut && account.Message.Value == "You cancelled the sign-in.");

            AddStep("sign in, then cancel here", () => account.SignIn());
            AddUntilStep("waiting", () => account.Message.Value.StartsWith("Waiting", StringComparison.Ordinal));
            AddStep("cancel", () => account.CancelSignIn());
            AddAssert("signed out", () => account.State.Value == AccountState.SignedOut);

            AddStep("a server sending somewhere else", () =>
            {
                server.AuthorizeUrl = "https://phish.example/osu-login";
                account.SignIn();
            });
            AddUntilStep("not opened", () => account.State.Value == AccountState.SignedOut && account.Message.Value.Contains("unexpected", StringComparison.Ordinal));
            AddAssert("nothing opened", () => account.LastOpenedUrl == "https://osu.ppy.sh/oauth/authorize?x");

            AddStep("server down", () =>
            {
                server.Down = true;
                account.SignIn();
            });
            AddUntilStep("explained", () => account.State.Value == AccountState.SignedOut && account.Message.Value == "Couldn't reach the server.");
        }

        [Test]
        public void TestStaleSignInIsIgnored()
        {
            int? firstPort = null;

            show(db => db.SetSetting(Account.SERVER_SETTING, "https://offbeat.test/"));
            AddUntilStep("loaded", () => screen.IsLoaded);
            AddStep("sign in", () => account.SignIn());
            AddUntilStep("waiting", () => server.Port != null && account.LastOpenedUrl != null);
            AddStep("cancel and start again", () =>
            {
                firstPort = server.Port;
                account.CancelSignIn();
                account.SignIn();
            });
            AddUntilStep("a new listener", () => server.Port != firstPort);
            AddStep("the second one finishes", () => server.BrowserReturnsAsync("code=" + FakeServer.CODE).GetAwaiter().GetResult());
            AddUntilStep("signed in", () => account.State.Value == AccountState.SignedIn);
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
