using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using NUnit.Framework;
using Offbeat.Core.Updates;

namespace Offbeat.Core.Tests.Updates
{
    [TestFixture]
    public class ReleaseFeedTest
    {
        [TestCase("v1.2.3", "1.2.3")]
        [TestCase("1.2.3", "1.2.3")]
        [TestCase("1.2.3+abcdef", "1.2.3")]
        [TestCase(" V10.0.1 ", "10.0.1")]
        [TestCase("1.3.0-beta", null)]
        [TestCase("1.2", null)]
        [TestCase("1.2.3.4", null)]
        [TestCase("one.two.three", null)]
        [TestCase("", null)]
        [TestCase(null, null)]
        public void TestVersions(string? text, string? expected) =>
            Assert.That(ReleaseFeed.ParseVersion(text)?.ToString(), Is.EqualTo(expected));

        private const string latest = """
            {"tag_name":"v1.4.0","html_url":"https://github.com/Dominicode-s/offbeat/releases/tag/v1.4.0","draft":false,"prerelease":false,
             "assets":[
               {"name":"Offbeat-win-x64.zip","size":52000000,"browser_download_url":"https://github.com/Dominicode-s/offbeat/releases/download/v1.4.0/Offbeat-win-x64.zip"},
               {"name":"Offbeat-win-x64.zip.sha256","size":85,"browser_download_url":"https://github.com/Dominicode-s/offbeat/releases/download/v1.4.0/Offbeat-win-x64.zip.sha256"},
               {"name":"notes.txt","size":10,"browser_download_url":"https://github.com/x"}]}
            """;

        [Test]
        public void TestLatestRelease()
        {
            var release = ReleaseFeed.ParseLatest(latest)!;
            Assert.That(release.Version, Is.EqualTo(new Version(1, 4, 0)));
            Assert.That(release.Package.AbsoluteUri, Does.EndWith("/v1.4.0/Offbeat-win-x64.zip"));
            Assert.That(release.Checksum.AbsoluteUri, Does.EndWith(".zip.sha256"));
            Assert.That(release.PackageSize, Is.EqualTo(52_000_000));
        }

        [TestCase("\"prerelease\":false", "\"prerelease\":true")]
        [TestCase("\"draft\":false", "\"draft\":true")]
        [TestCase("\"tag_name\":\"v1.4.0\"", "\"tag_name\":\"nightly\"")]
        [TestCase("https://github.com/Dominicode-s/offbeat/releases/download/v1.4.0/Offbeat-win-x64.zip\"", "http://github.com/x.zip\"")] // not https
        [TestCase("https://github.com/Dominicode-s/offbeat/releases/download/v1.4.0/Offbeat-win-x64.zip\"", "https://evil.example/x.zip\"")]
        [TestCase("\"size\":52000000", "\"size\":999999999999")]
        [TestCase("{\"name\":\"Offbeat-win-x64.zip.sha256\"", "{\"name\":\"other\"")]
        public void TestUnusableReleasesAreSkipped(string from, string to) => Assert.That(ReleaseFeed.ParseLatest(latest.Replace(from, to, StringComparison.Ordinal)), Is.Null);

        [Test]
        public void TestNotAReleaseAtAll()
        {
            Assert.Throws<FormatException>(() => ReleaseFeed.ParseLatest("not json"));
            Assert.Throws<FormatException>(() => ReleaseFeed.ParseLatest("[]"));
            Assert.That(ReleaseFeed.ParseLatest("{\"message\":\"Not Found\"}"), Is.Null);
        }

        [Test]
        public void TestChecksums()
        {
            byte[] data = Encoding.UTF8.GetBytes("package");
            string hex = Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

            Assert.That(ReleaseFeed.Matches(new MemoryStream(data), ReleaseFeed.ParseChecksum($"{hex}  Offbeat-win-x64.zip\n")), Is.True);
            Assert.That(ReleaseFeed.Matches(new MemoryStream(data), ReleaseFeed.ParseChecksum(hex.ToUpperInvariant())), Is.True);
            Assert.That(ReleaseFeed.Matches(new MemoryStream(Encoding.UTF8.GetBytes("tampered")), ReleaseFeed.ParseChecksum(hex)), Is.False);
            Assert.Throws<FormatException>(() => ReleaseFeed.ParseChecksum("abc"));
            Assert.Throws<FormatException>(() => ReleaseFeed.ParseChecksum(new string('z', 64)));
        }
    }
}
