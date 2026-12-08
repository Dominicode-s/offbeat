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
            Assert.That(activity.GetProperty("timestamps").GetProperty("start").GetInt64(), Is.EqualTo(since.ToUnixTimeMilliseconds()));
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

        [Test]
        public async Task TestPingsAreAnsweredOnTheWay()
        {
            using var stream = new DuplexStream();
            await DiscordPresence.WriteFrameAsync(stream.Incoming, DiscordPresence.OP_PING, Encoding.UTF8.GetBytes("{\"p\":1}"), CancellationToken.None);
            await DiscordPresence.WriteFrameAsync(stream.Incoming, DiscordPresence.OP_FRAME, Encoding.UTF8.GetBytes("{\"evt\":null}"), CancellationToken.None);
            stream.Incoming.Position = 0;

            var (op, payload) = await DiscordPresence.AnswerAsync(stream, CancellationToken.None);
            Assert.That((op, Encoding.UTF8.GetString(payload)), Is.EqualTo((DiscordPresence.OP_FRAME, "{\"evt\":null}")));

            stream.Outgoing.Position = 0;
            var (pong, body) = await DiscordPresence.ReadFrameAsync(stream.Outgoing, CancellationToken.None);
            Assert.That((pong, Encoding.UTF8.GetString(body)), Is.EqualTo((DiscordPresence.OP_PONG, "{\"p\":1}")));
        }

        [Test]
        public void TestErrors()
        {
            Assert.That(DiscordPresence.IsError(Encoding.UTF8.GetBytes("""{"cmd":"SET_ACTIVITY","evt":"ERROR","data":{"code":4000}}""")), Is.True);
            Assert.That(DiscordPresence.IsError(Encoding.UTF8.GetBytes("""{"cmd":"SET_ACTIVITY","evt":null}""")), Is.False);
            Assert.That(DiscordPresence.IsError(Encoding.UTF8.GetBytes("nonsense")), Is.True);
        }

        [Test]
        public void TestSilenceTimesOut()
        {
            using var stream = new BlockingStream();
            Assert.ThrowsAsync<TimeoutException>(() => DiscordPresence.AnswerAsync(stream, CancellationToken.None));
        }

        /// <summary>Reads from one buffer, writes to another.</summary>
        private sealed class DuplexStream : System.IO.Stream
        {
            public System.IO.MemoryStream Incoming { get; } = new System.IO.MemoryStream();
            public System.IO.MemoryStream Outgoing { get; } = new System.IO.MemoryStream();
            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => true;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override int Read(byte[] buffer, int offset, int count) => Incoming.Read(buffer, offset, count);
            public override long Seek(long offset, System.IO.SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => Outgoing.Write(buffer, offset, count);
        }

        /// <summary>Never answers.</summary>
        private sealed class BlockingStream : System.IO.Stream
        {
            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => true;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
                return 0;
            }
            public override long Seek(long offset, System.IO.SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) { }
        }
    }
}
