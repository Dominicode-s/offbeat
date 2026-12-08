using System;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Offbeat.Game.Online;

namespace Offbeat.Game.Tests.Online
{
    [TestFixture]
    public class LoopbackListenerTest
    {
        [Test]
        public async Task TestReturnWithCode()
        {
            using var listener = new LoopbackListener();
            var wait = listener.WaitAsync(timeout());

            using var browser = new HttpClient();
            string page = await browser.GetStringAsync(url(listener, $"tag={listener.Tag}&code=abc"));

            Assert.That(await wait, Is.EqualTo(((string?)"abc", (string?)null)));
            Assert.That(page, Does.Contain("Signed in"));
        }

        [Test]
        public async Task TestIdleConnectionsDontBlockTheBrowser()
        {
            using var listener = new LoopbackListener();
            var wait = listener.WaitAsync(timeout());

            // A browser's speculative socket: connects, sends nothing.
            using var idle = new TcpClient();
            await idle.ConnectAsync("127.0.0.1", listener.Port);

            using var browser = new HttpClient();
            await browser.GetStringAsync(url(listener, $"tag={listener.Tag}&code=abc"));

            Assert.That((await wait).Code, Is.EqualTo("abc"));
        }

        [Test]
        public async Task TestRequestsWithoutTheTagAreIgnored()
        {
            using var listener = new LoopbackListener();
            var wait = listener.WaitAsync(timeout());

            using var page = new HttpClient();
            var poke = await page.GetAsync(url(listener, "error=cancelled"));
            Assert.That((int)poke.StatusCode, Is.EqualTo(404));
            await page.GetAsync(url(listener, "tag=wrong&code=junk"));
            await page.GetAsync(new Uri($"http://127.0.0.1:{listener.Port}/favicon.ico"));
            Assert.That(wait.IsCompleted, Is.False, "still waiting for the real return");

            await page.GetStringAsync(url(listener, $"tag={listener.Tag}&error=cancelled"));
            Assert.That(await wait, Is.EqualTo(((string?)null, (string?)"cancelled")));
        }

        [Test]
        public void TestCancelled()
        {
            using var listener = new LoopbackListener();
            using var cancel = new CancellationTokenSource(200);
            Assert.CatchAsync<OperationCanceledException>(() => listener.WaitAsync(cancel.Token));
        }

        private static Uri url(LoopbackListener listener, string query) => new Uri($"http://127.0.0.1:{listener.Port}{LoopbackListener.PATH}?{query}");

        private static CancellationToken timeout() => new CancellationTokenSource(TimeSpan.FromSeconds(20)).Token;
    }
}
