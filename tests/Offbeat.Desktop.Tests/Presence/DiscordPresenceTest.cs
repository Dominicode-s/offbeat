using System;
using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Offbeat.Desktop.Presence;
using Offbeat.Game.Presence;

namespace Offbeat.Desktop.Tests.Presence
{
    [TestFixture]
    public class DiscordPresenceTest
    {
        [Test]
        public void TestActivityJson()
        {
            var since = new DateTimeOffset(2026, 12, 8, 20, 0, 0, TimeSpan.Zero);
            using var json = JsonDocument.Parse(DiscordPresence.SetActivityJson(new PresenceActivity("Training: Stream · 200 BPM", "Ranked", since), 1234, "n"));
            var root = json.RootElement;
            Assert.That(root.GetProperty("cmd").GetString(), Is.EqualTo("SET_ACTIVITY"));
            Assert.That(root.GetProperty("nonce").GetString(), Is.EqualTo("n"));
            var args = root.GetProperty("args");
            Assert.That(args.GetProperty("pid").GetInt32(), Is.EqualTo(1234));
            var activity = args.GetProperty("activity");
            Assert.That(activity.GetProperty("details").GetString(), Is.EqualTo("Training: Stream · 200 BPM"));
            Assert.That(activity.GetProperty("state").GetString(), Is.EqualTo("Ranked"));
            Assert.That(activity.GetProperty("timestamps").GetProperty("start").GetInt64(), Is.EqualTo(since.ToUnixTimeSeconds()));
        }

        [Test]
        public void TestClearing()
        {
            using var json = JsonDocument.Parse(DiscordPresence.SetActivityJson(null, 1, "n"));
            Assert.That(json.RootElement.GetProperty("args").GetProperty("activity").ValueKind, Is.EqualTo(JsonValueKind.Null));
        }

        [Test]
        public async Task TestFramesRoundTrip()
        {
            using var stream = new System.IO.MemoryStream();
            await DiscordPresence.WriteFrameAsync(stream, DiscordPresence.OP_FRAME, Encoding.UTF8.GetBytes("{}"), CancellationToken.None);
            stream.Position = 0;
            var (op, payload) = await DiscordPresence.ReadFrameAsync(stream, CancellationToken.None);
            Assert.That((op, Encoding.UTF8.GetString(payload)), Is.EqualTo((DiscordPresence.OP_FRAME, "{}")));
        }

        [Test]
        public void TestOversizedFramesRefused()
        {
            using var stream = new System.IO.MemoryStream(new byte[] { 1, 0, 0, 0, 0xFF, 0xFF, 0xFF, 0x7F });
            Assert.ThrowsAsync<System.IO.InvalidDataException>(() => DiscordPresence.ReadFrameAsync(stream, CancellationToken.None));
        }

        [Test]
        [Platform("Win")]
        public async Task TestTalksToDiscord()
        {
            // A pretend Discord on its own pipe name: answers the handshake, then acknowledges each command.
            string prefix = "offbeat-test-discord-" + Guid.NewGuid().ToString("N") + "-";
            var received = new ConcurrentQueue<(int Op, string Json)>();
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(20));

            var fake = Task.Run(async () =>
            {
                await using var server = new NamedPipeServerStream(prefix + "0", PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                await server.WaitForConnectionAsync(stop.Token);
                while (!stop.IsCancellationRequested)
                {
                    var (op, payload) = await DiscordPresence.ReadFrameAsync(server, stop.Token);
                    received.Enqueue((op, Encoding.UTF8.GetString(payload)));
                    await DiscordPresence.WriteFrameAsync(server, DiscordPresence.OP_FRAME, Encoding.UTF8.GetBytes("""{"evt":"READY"}"""), stop.Token);
                }
            });

            using (var presence = new DiscordPresence("123456789", prefix))
            {
                presence.Show(new PresenceActivity("Training: Stream", null, null));
                while (presence.Sent < 1 && !stop.IsCancellationRequested)
                    await Task.Delay(20);

                Assert.That(presence.Connected, Is.True);
            }

            Assert.That(received.TryDequeue(out var handshake), Is.True);
            Assert.That(handshake.Op, Is.EqualTo(DiscordPresence.OP_HANDSHAKE));
            Assert.That(handshake.Json, Does.Contain("\"client_id\":\"123456789\""));
            Assert.That(received.TryDequeue(out var set), Is.True);
            Assert.That(set.Json, Does.Contain("Training: Stream"));

            stop.Cancel();
            try
            {
                await fake;
            }
            catch (Exception e) when (e is OperationCanceledException or System.IO.IOException or System.IO.EndOfStreamException)
            {
            }
        }
    }
}
