using System;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Offbeat.Core.Updates;
using Offbeat.Desktop.Updates;
using Offbeat.Game.Updates;

namespace Offbeat.Desktop.Tests.Updates
{
    [TestFixture]
    public class ZipInstallerTest
    {
        private string folder = null!;

        [SetUp]
        public void SetUp()
        {
            folder = Path.Combine(Path.GetTempPath(), "offbeat-update-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(folder, "licenses"));
            File.WriteAllText(Path.Combine(folder, "Offbeat.exe"), "old exe");
            File.WriteAllText(Path.Combine(folder, "licenses", "offbeat-MIT.txt"), "old licence");
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, true);
        }

        private static byte[] package(params (string Name, string Text)[] files)
        {
            using var memory = new MemoryStream();
            using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
            {
                foreach (var (name, text) in files)
                {
                    using var writer = new StreamWriter(zip.CreateEntry(name).Open());
                    writer.Write(text);
                }
            }

            return memory.ToArray();
        }

        private static readonly Release release = new Release(new Version(1, 2, 0), "v1.2.0",
            new Uri("https://github.com/Dominicode-s/offbeat/releases/download/v1.2.0/Offbeat-win-x64.zip"), 1000,
            new Uri("https://github.com/Dominicode-s/offbeat/releases/download/v1.2.0/Offbeat-win-x64.zip.sha256"),
            new Uri("https://github.com/Dominicode-s/offbeat/releases/tag/v1.2.0"));

        private ZipInstaller installer(byte[] zip, string? checksum = null, Action<string, string[]>? start = null, string exe = "Offbeat.exe", string[]? args = null) =>
            new ZipInstaller(Path.Combine(folder, exe), args,
                () => new Files(zip, checksum ?? Convert.ToHexString(SHA256.HashData(zip)).ToLowerInvariant() + "  Offbeat-win-x64.zip"),
                start ?? ((_, _) => { }));

        [Test]
        public async Task TestDownloadApplyAndCleanUp()
        {
            string? started = null;
            string[] startedWith = Array.Empty<string>();
            var zip = package(("Offbeat.exe", "new exe"), ("licenses/offbeat-MIT.txt", "new licence"));
            var install = installer(zip, start: (exe, args) => (started, startedWith) = (exe, args), args: new[] { "--portable", "--after-update=1" });
            File.WriteAllText(Path.Combine(folder, "notes.old"), "the player's, not ours");
            Directory.CreateDirectory(Path.Combine(folder, "stuff"));
            File.WriteAllText(Path.Combine(folder, "stuff", "thesis.docx.old"), "also the player's");
            double last = 0;

            await install.DownloadAsync(release, new SyncProgress(p => last = p), CancellationToken.None);
            Assert.That(last, Is.EqualTo(1));
            Assert.That(File.ReadAllText(Path.Combine(folder, ZipInstaller.STAGING, "Offbeat.exe")), Is.EqualTo("new exe"));
            Assert.That(File.ReadAllText(Path.Combine(folder, "Offbeat.exe")), Is.EqualTo("old exe"), "nothing changes until restart");

            install.ApplyAndRestart();
            Assert.That(File.ReadAllText(Path.Combine(folder, "Offbeat.exe")), Is.EqualTo("new exe"));
            Assert.That(File.ReadAllText(Path.Combine(folder, "licenses", "offbeat-MIT.txt")), Is.EqualTo("new licence"));
            Assert.That(File.ReadAllText(Path.Combine(folder, "Offbeat.exe" + ZipInstaller.OLD_SUFFIX)), Is.EqualTo("old exe"), "the running one moved aside");
            Assert.That(Directory.Exists(Path.Combine(folder, ZipInstaller.STAGING)), Is.False);
            Assert.That(started, Is.EqualTo(Path.Combine(folder, "Offbeat.exe")));
            Assert.That(startedWith, Is.EqualTo(new[] { "--portable", ZipInstaller.AFTER_UPDATE + Environment.ProcessId }), "its arguments, and this process to wait for");

            install.ApplyAndRestart();
            Assert.That(started, Is.Not.Null, "a second click does nothing");

            install.CleanUp();
            Assert.That(File.Exists(Path.Combine(folder, "Offbeat.exe" + ZipInstaller.OLD_SUFFIX)), Is.False);
            Assert.That(File.Exists(Path.Combine(folder, "licenses", "offbeat-MIT.txt" + ZipInstaller.OLD_SUFFIX)), Is.False);
            Assert.That(File.Exists(Path.Combine(folder, "notes.old")) && File.Exists(Path.Combine(folder, "stuff", "thesis.docx.old")), Is.True, "nothing else touched");
            Assert.That(File.Exists(Path.Combine(folder, ZipInstaller.MOVED_LIST)), Is.False);
        }

        [Test]
        public async Task TestFailingToMoveTheNewFileInPutsTheOldOneBack()
        {
            var install = installer(package(("Offbeat.exe", "new exe")));
            await install.DownloadAsync(release, new SyncProgress(_ => { }), CancellationToken.None);

            // The staged exe is held open (say by antivirus): the old one is moved aside, then the new one can't follow.
            using (new FileStream(Path.Combine(folder, ZipInstaller.STAGING, "Offbeat.exe"), FileMode.Open, FileAccess.Read, FileShare.Read))
                Assert.Throws<UpdateException>(install.ApplyAndRestart);

            Assert.That(File.ReadAllText(Path.Combine(folder, "Offbeat.exe")), Is.EqualTo("old exe"), "never left without an exe");
            Assert.That(File.Exists(Path.Combine(folder, "Offbeat.exe" + ZipInstaller.OLD_SUFFIX)), Is.False);
        }

        [Test]
        public async Task TestANewVersionThatWontStartIsExplained()
        {
            var install = installer(package(("Offbeat.exe", "new exe")), start: (_, _) => throw new System.ComponentModel.Win32Exception(5));
            await install.DownloadAsync(release, new SyncProgress(_ => { }), CancellationToken.None);
            Assert.That(Assert.Throws<UpdateException>(install.ApplyAndRestart)!.Message, Does.Contain("Restart Offbeat"));
            Assert.That(File.ReadAllText(Path.Combine(folder, "Offbeat.exe")), Is.EqualTo("new exe"));
        }

        [Test]
        public async Task TestARenamedExeIsUpdatedUnderItsName()
        {
            File.Move(Path.Combine(folder, "Offbeat.exe"), Path.Combine(folder, "Offbeat (1).exe"));
            string? started = null;
            var install = installer(package(("Offbeat.exe", "new exe")), start: (exe, _) => started = exe, exe: "Offbeat (1).exe");

            await install.DownloadAsync(release, new SyncProgress(_ => { }), CancellationToken.None);
            install.ApplyAndRestart();

            Assert.That(File.ReadAllText(Path.Combine(folder, "Offbeat (1).exe")), Is.EqualTo("new exe"));
            Assert.That(File.Exists(Path.Combine(folder, "Offbeat.exe")), Is.False);
            Assert.That(started, Is.EqualTo(Path.Combine(folder, "Offbeat (1).exe")));
        }

        [Test]
        public async Task TestAFailedInstallIsUndone()
        {
            bool started = false;
            var install = installer(package(("Offbeat.exe", "new exe"), ("licenses/new.txt", "new"), ("licenses/offbeat-MIT.txt", "new licence")),
                start: (_, _) => started = true);
            await install.DownloadAsync(release, new SyncProgress(_ => { }), CancellationToken.None);

            // The licence is open elsewhere, so it can't be moved aside.
            using (new FileStream(Path.Combine(folder, "licenses", "offbeat-MIT.txt"), FileMode.Open, FileAccess.Read, FileShare.None))
                Assert.Throws<UpdateException>(install.ApplyAndRestart);

            Assert.That(started, Is.False);
            Assert.That(File.ReadAllText(Path.Combine(folder, "Offbeat.exe")), Is.EqualTo("old exe"));
            Assert.That(File.Exists(Path.Combine(folder, "licenses", "new.txt")), Is.False, "new files taken back out");
            Assert.That(File.ReadAllText(Path.Combine(folder, ZipInstaller.STAGING, "Offbeat.exe")), Is.EqualTo("new exe"), "still staged, to try again");

            install.ApplyAndRestart();
            Assert.That(started && File.ReadAllText(Path.Combine(folder, "Offbeat.exe")) == "new exe", Is.True);
        }

        [Test]
        public void TestATamperedPackageIsRefused()
        {
            var zip = package(("Offbeat.exe", "new exe"));
            var install = installer(zip, checksum: new string('0', 64));
            var e = Assert.ThrowsAsync<UpdateException>(() => install.DownloadAsync(release, new SyncProgress(_ => { }), CancellationToken.None));
            Assert.That(e!.Message, Does.Contain("checksum"));
            Assert.That(Directory.Exists(Path.Combine(folder, ZipInstaller.STAGING)), Is.False);
        }

        [Test]
        public void TestFilesOutsideTheFolderAreRefused()
        {
            var install = installer(package(("Offbeat.exe", "new exe"), ("../evil.txt", "x")));
            Assert.ThrowsAsync<UpdateException>(() => install.DownloadAsync(release, new SyncProgress(_ => { }), CancellationToken.None));
            Assert.That(File.Exists(Path.Combine(Path.GetDirectoryName(folder)!, "evil.txt")), Is.False);
        }

        [Test]
        public void TestAPackageWithoutOffbeatIsRefused()
        {
            var install = installer(package(("readme.txt", "hi")));
            Assert.ThrowsAsync<UpdateException>(() => install.DownloadAsync(release, new SyncProgress(_ => { }), CancellationToken.None));
        }

        [Test]
        public void TestOnlyGitHubDownloads()
        {
            var install = installer(package(("Offbeat.exe", "x")));
            var elsewhere = release with { Package = new Uri("https://example.com/x.zip") };
            Assert.ThrowsAsync<UpdateException>(() => install.DownloadAsync(elsewhere, new SyncProgress(_ => { }), CancellationToken.None));
        }

        [Test]
        public void TestNothingToApply() => Assert.Throws<UpdateException>(() => installer(package()).ApplyAndRestart());

        private sealed class SyncProgress : IProgress<double>
        {
            private readonly Action<double> report;

            public SyncProgress(Action<double> report)
            {
                this.report = report;
            }

            public void Report(double value) => report(value);
        }

        /// <summary>GitHub's download servers, as far as the installer can tell.</summary>
        private sealed class Files : HttpMessageHandler
        {
            private readonly byte[] zip;
            private readonly string checksum;

            public Files(byte[] zip, string checksum)
            {
                this.zip = zip;
                this.checksum = checksum;
            }

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
                Task.FromResult(request.RequestUri!.AbsolutePath.EndsWith(".sha256", StringComparison.Ordinal)
                    ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(checksum) }
                    : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(zip) });
        }
    }
}
