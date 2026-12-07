using NUnit.Framework;
using Offbeat.Game.Online;

namespace Offbeat.Game.Tests.Online
{
    [TestFixture]
    public class OnlineApiTest
    {
        [TestCase("https://offbeat.example.com", "https://offbeat.example.com/")]
        [TestCase("  https://offbeat.example.com/  ", "https://offbeat.example.com/")]
        [TestCase("https://example.com/offbeat", "https://example.com/offbeat/")]
        [TestCase("http://localhost:8080", "http://localhost:8080/")]
        [TestCase("http://127.0.0.1:8080/", "http://127.0.0.1:8080/")]
        public void TestUsableServers(string text, string expected)
        {
            Assert.That(OnlineApi.ParseServer(text)?.ToString(), Is.EqualTo(expected));
        }

        [TestCase("http://offbeat.example.com")] // the session token would travel unencrypted
        [TestCase("ftp://offbeat.example.com")]
        [TestCase("offbeat.example.com")]
        [TestCase("https://offbeat.example.com/?x=1")]
        [TestCase("")]
        [TestCase(null)]
        public void TestUnusableServers(string? text)
        {
            Assert.That(OnlineApi.ParseServer(text), Is.Null);
        }
    }
}
