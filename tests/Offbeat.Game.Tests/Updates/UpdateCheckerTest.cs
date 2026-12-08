using System;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Offbeat.Core.Updates;
using Offbeat.Game.Store;
using Offbeat.Game.Tests.Store;
using Offbeat.Game.Tests.Visual;
using Offbeat.Game.Updates;
using osu.Framework.Graphics;
using osu.Framework.Testing;

namespace Offbeat.Game.Tests.Updates
{
    [TestFixture]
    public partial class UpdateCheckerTest : OffbeatTestScene
    {
        private const string latest = """
            {"tag_name":"v1.4.0","html_url":"https://github.com/Dominicode-s/offbeat/releases/tag/v1.4.0","draft":false,"prerelease":false,
             "assets":[
               {"name":"Offbeat-win-x64.zip","size":52000000,"browser_download_url":"https://github.com/Dominicode-s/offbeat/releases/download/v1.4.0/Offbeat-win-x64.zip"},
               {"name":"Offbeat-win-x64.zip.sha256","size":85,"browser_download_url":"https://github.com/Dominicode-s/offbeat/releases/download/v1.4.0/Offbeat-win-x64.zip.sha256"}]}
            """;

        private TempDatabase? temp;
        private UpdateChecker checker = null!;
        private FakeGitHub github = null!;
        private FakeInstaller installer = null!;
        private UpdatePanel panel = null!;

        private void setUp(string version, bool lastCheckedRecently = false) => AddStep($"running {version}", () =>
        {
            temp?.Dispose();
            temp = new TempDatabase();
            if (lastCheckedRecently)
                temp.Database.SetSetting(UpdateChecker.LAST_CHECK_SETTING, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString(System.Globalization.CultureInfo.InvariantCulture));
            github = new FakeGitHub();
            installer = new FakeInstaller();
            checker = new UpdateChecker(installer, ReleaseFeed.ParseVersion(version) ?? new Version(0, 0, 0), () => github);

            Child = new TestDependencies((typeof(LocalDatabase), temp.Database), (typeof(UpdateChecker), checker))
            {
                RelativeSizeAxes = Axes.Both,
                Children = new Drawable[] { checker, panel = new UpdatePanel() },
            };
        });

        [Test]
        public void TestOfferedDownloadedAndInstalled()
        {
            bool exited = false;
            setUp("1.3.2");
            AddStep("quit hook", () => checker.Exit = () => exited = true);
            AddUntilStep("offered", () => checker.State.Value == UpdateState.Available && checker.Available!.Version == new Version(1, 4, 0));
            AddAssert("said", () => panel.Status == "Offbeat 1.4.0 is out (you have 1.3.2).");
            AddStep("leave Home and come back", () =>
            {
                var holder = (osu.Framework.Graphics.Containers.Container)panel.Parent!;
                holder.Remove(panel, true);
                holder.Add(panel = new UpdatePanel());
            });
            AddUntilStep("the new panel shows it", () => panel.IsLoaded && panel.Status == "Offbeat 1.4.0 is out (you have 1.3.2).");
            AddStep("update", () => checker.Download());
            AddUntilStep("ready", () => checker.State.Value == UpdateState.Ready && installer.Downloaded?.Version == new Version(1, 4, 0));
            AddAssert("progress shown to the end", () => checker.Progress.Value == 1);
            AddStep("restart", () => checker.Restart());
            AddAssert("installed and quit", () => installer.Applied && exited);
        }

        [Test]
        public void TestUpToDate()
        {
            setUp("1.4.0");
            AddUntilStep("up to date", () => checker.State.Value == UpdateState.UpToDate && checker.Available == null);
            AddAssert("said", () => panel.Status == "Offbeat 1.4.0 is up to date.");
        }

        [Test]
        public void TestDevelopmentBuildsNeverCheck()
        {
            setUp("0.0.0");
            AddWaitStep("a while", 5);
            AddAssert("never asked", () => github.Requests == 0 && checker.State.Value == UpdateState.Idle);
            AddAssert("nothing shown", () => panel.Alpha == 0);
        }

        [Test]
        public void TestChecksAtMostDaily()
        {
            setUp("1.3.2", lastCheckedRecently: true);
            AddWaitStep("a while", 5);
            AddAssert("not asked again today", () => github.Requests == 0);
            AddStep("check now", () => checker.Check());
            AddUntilStep("asked when told to", () => github.Requests == 1 && checker.State.Value == UpdateState.Available);
        }

        [Test]
        public void TestTurnedOff()
        {
            setUp("1.3.2", lastCheckedRecently: true);
            AddStep("turn it off", () => checker.Automatic = false);
            AddAssert("kept", () => temp!.Database.GetSetting(UpdateChecker.AUTO_SETTING) == "0" && !checker.Automatic);
        }

        [Test]
        public void TestFailuresAreExplained()
        {
            setUp("1.3.2", lastCheckedRecently: true);
            AddStep("GitHub's down; check", () =>
            {
                github.Status = HttpStatusCode.InternalServerError;
                checker.Check();
            });
            AddUntilStep("failed", () => checker.State.Value == UpdateState.Failed && panel.Status == "Couldn't check for updates.");
            AddStep("back up; try again", () =>
            {
                github.Status = HttpStatusCode.OK;
                checker.Check();
            });
            AddUntilStep("offered", () => checker.State.Value == UpdateState.Available);
            AddStep("a bad download", () =>
            {
                installer.Fail = "The download didn't match its checksum.";
                checker.Download();
            });
            AddUntilStep("explained", () => checker.State.Value == UpdateState.Failed && panel.Status == "The download didn't match its checksum.");
        }

        [TearDownSteps]
        public void TearDownSteps() => AddStep("clean up", () =>
        {
            Child = new osu.Framework.Graphics.Containers.Container();
            temp?.Dispose();
            temp = null;
        });

        private sealed class FakeGitHub : HttpMessageHandler
        {
            public int Requests;
            public HttpStatusCode Status = HttpStatusCode.OK;

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                Interlocked.Increment(ref Requests);
                return Task.FromResult(new HttpResponseMessage(Status) { Content = new StringContent(Status == HttpStatusCode.OK ? latest : "{}") });
            }
        }

        private sealed class FakeInstaller : IUpdateInstaller
        {
            public Release? Downloaded;
            public bool Applied;
            public string? Fail;

            public Task DownloadAsync(Release release, IProgress<double> progress, CancellationToken cancellation)
            {
                if (Fail != null)
                    throw new UpdateException(Fail);
                progress.Report(0.5);
                progress.Report(1);
                Downloaded = release;
                return Task.CompletedTask;
            }

            public void ApplyAndRestart() => Applied = true;
        }
    }
}
