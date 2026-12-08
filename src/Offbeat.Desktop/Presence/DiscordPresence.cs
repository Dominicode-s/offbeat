using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Offbeat.Game.Presence;

namespace Offbeat.Desktop.Presence
{
    /// <summary>
    /// Discord Rich Presence over Discord's local IPC pipe (<c>discord-ipc-0</c> to <c>-9</c>): a handshake with the
    /// application id, then SET_ACTIVITY. Runs on its own task; if Discord isn't running it tries again now and then.
    /// </summary>
    internal sealed class DiscordPresence : IPresenceSink, IDisposable
    {
        public const int OP_HANDSHAKE = 0;
        public const int OP_FRAME = 1;
        public const int OP_CLOSE = 2;

        /// <summary>Discord allows 5 updates per 20 s: one every 4 s at most.</summary>
        public static readonly TimeSpan MIN_INTERVAL = TimeSpan.FromSeconds(4);

        /// <summary>How long to wait before looking for Discord again.</summary>
        public static readonly TimeSpan RETRY_INTERVAL = TimeSpan.FromSeconds(30);

        /// <summary>The largest frame read from Discord; its answers are small.</summary>
        public const int MAX_FRAME_BYTES = 64 * 1024;

        private readonly string clientId;
        private readonly string pipePrefix;
        private readonly CancellationTokenSource stopping = new CancellationTokenSource();
        private readonly SemaphoreSlim changed = new SemaphoreSlim(0, 1);
        private readonly Task worker;
        private readonly object gate = new object();
        private PresenceActivity? wanted;
        private bool hasWanted;

        /// <param name="clientId">The Discord application's id (public: it's in every client).</param>
        /// <param name="pipePrefix">The pipe name before its number (tests use their own).</param>
        public DiscordPresence(string clientId, string pipePrefix = "discord-ipc-")
        {
            this.clientId = clientId ?? throw new ArgumentNullException(nameof(clientId));
            this.pipePrefix = pipePrefix;
            worker = Task.Run(() => runAsync(stopping.Token));
        }

        /// <summary>Whether it's connected to Discord now (for tests).</summary>
        public bool Connected { get; private set; }

        /// <summary>Updates sent (for tests).</summary>
        public int Sent { get; private set; }

        public void Show(PresenceActivity? activity)
        {
            lock (gate)
            {
                wanted = activity;
                hasWanted = true;
            }

            if (changed.CurrentCount == 0)
            {
                try
                {
                    changed.Release();
                }
                catch (SemaphoreFullException)
                {
                    // Already signalled.
                }
            }
        }

        public void Dispose()
        {
            stopping.Cancel();
            try
            {
                worker.Wait(TimeSpan.FromSeconds(2));
            }
            catch (AggregateException)
            {
                // It's stopping anyway.
            }

            // The token source and semaphore aren't disposed: the worker may still hold them if it didn't stop in time.
        }

        private async Task runAsync(CancellationToken cancellation)
        {
            while (!cancellation.IsCancellationRequested)
            {
                try
                {
                    // Nothing to do until there's something to show.
                    await changed.WaitAsync(cancellation).ConfigureAwait(false);

                    await using var pipe = await connectAsync(cancellation).ConfigureAwait(false);
                    if (pipe == null)
                    {
                        // Not running: keep the latest wish and look again later.
                        signalAgain();
                        await Task.Delay(RETRY_INTERVAL, cancellation).ConfigureAwait(false);
                        continue;
                    }

                    Connected = true;
                    signalAgain(); // send what's wanted straight away
                    while (!cancellation.IsCancellationRequested)
                    {
                        await changed.WaitAsync(cancellation).ConfigureAwait(false);

                        PresenceActivity? activity;
                        lock (gate)
                        {
                            if (!hasWanted)
                                continue;
                            activity = wanted;
                        }

                        await WriteFrameAsync(pipe, OP_FRAME, Encoding.UTF8.GetBytes(SetActivityJson(activity, Environment.ProcessId, Guid.NewGuid().ToString())), cancellation)
                            .ConfigureAwait(false);
                        var (op, _) = await ReadFrameAsync(pipe, cancellation).ConfigureAwait(false);
                        if (op == OP_CLOSE)
                            break;
                        Sent++;

                        await Task.Delay(MIN_INTERVAL, cancellation).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception e) when (e is IOException or InvalidDataException or ObjectDisposedException or UnauthorizedAccessException or TimeoutException)
                {
                    // Discord closed or answered nonsense: start over, later.
                    osu.Framework.Logging.Logger.Log($"Discord presence: {e.Message}");
                }

                Connected = false;
                signalAgain();
                try
                {
                    await Task.Delay(RETRY_INTERVAL, cancellation).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }

        private void signalAgain()
        {
            if (changed.CurrentCount == 0)
                changed.Release();
        }

        /// <summary>The first Discord pipe that answers the handshake, or null if none does.</summary>
        private async Task<NamedPipeClientStream?> connectAsync(CancellationToken cancellation)
        {
            for (int i = 0; i < 10; i++)
            {
                var pipe = new NamedPipeClientStream(".", pipePrefix + i, PipeDirection.InOut, PipeOptions.Asynchronous);
                try
                {
                    await pipe.ConnectAsync(200, cancellation).ConfigureAwait(false);
                    await WriteFrameAsync(pipe, OP_HANDSHAKE, Encoding.UTF8.GetBytes(HandshakeJson(clientId)), cancellation).ConfigureAwait(false);

                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
                    timeout.CancelAfter(TimeSpan.FromSeconds(5));
                    var (op, _) = await ReadFrameAsync(pipe, timeout.Token).ConfigureAwait(false);
                    if (op == OP_FRAME)
                        return pipe;
                }
                catch (Exception e) when (e is IOException or TimeoutException or InvalidDataException or UnauthorizedAccessException
                                              || (e is OperationCanceledException && !cancellation.IsCancellationRequested))
                {
                    // Not this one.
                }

                await pipe.DisposeAsync().ConfigureAwait(false);
            }

            return null;
        }

        public static string HandshakeJson(string clientId)
        {
            using var stream = new MemoryStream();
            using (var json = new Utf8JsonWriter(stream))
            {
                json.WriteStartObject();
                json.WriteNumber("v", 1);
                json.WriteString("client_id", clientId);
                json.WriteEndObject();
            }

            return Encoding.UTF8.GetString(stream.ToArray());
        }

        /// <summary>The SET_ACTIVITY command; a null activity clears it.</summary>
        public static string SetActivityJson(PresenceActivity? activity, int processId, string nonce)
        {
            using var stream = new MemoryStream();
            using (var json = new Utf8JsonWriter(stream))
            {
                json.WriteStartObject();
                json.WriteString("cmd", "SET_ACTIVITY");
                json.WriteStartObject("args");
                json.WriteNumber("pid", processId);
                if (activity == null)
                {
                    json.WriteNull("activity");
                }
                else
                {
                    json.WriteStartObject("activity");
                    json.WriteString("details", activity.Details);
                    if (activity.State != null)
                        json.WriteString("state", activity.State);
                    if (activity.Since is DateTimeOffset since)
                    {
                        json.WriteStartObject("timestamps");
                        json.WriteNumber("start", since.ToUnixTimeSeconds());
                        json.WriteEndObject();
                    }

                    json.WriteBoolean("instance", false);
                    json.WriteEndObject();
                }

                json.WriteEndObject();
                json.WriteString("nonce", nonce);
                json.WriteEndObject();
            }

            return Encoding.UTF8.GetString(stream.ToArray());
        }

        /// <summary>A frame: opcode and length (little-endian 32-bit each), then the JSON.</summary>
        public static async Task WriteFrameAsync(Stream stream, int op, byte[] payload, CancellationToken cancellation)
        {
            var frame = new byte[8 + payload.Length];
            BinaryPrimitives.WriteInt32LittleEndian(frame, op);
            BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(4), payload.Length);
            payload.CopyTo(frame, 8);
            await stream.WriteAsync(frame, cancellation).ConfigureAwait(false);
            await stream.FlushAsync(cancellation).ConfigureAwait(false);
        }

        public static async Task<(int Op, byte[] Payload)> ReadFrameAsync(Stream stream, CancellationToken cancellation)
        {
            var header = new byte[8];
            await stream.ReadExactlyAsync(header, cancellation).ConfigureAwait(false);
            int op = BinaryPrimitives.ReadInt32LittleEndian(header);
            int length = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(4));
            if (length is < 0 or > MAX_FRAME_BYTES)
                throw new InvalidDataException($"A frame of {length} bytes.");

            var payload = new byte[length];
            await stream.ReadExactlyAsync(payload, cancellation).ConfigureAwait(false);
            return (op, payload);
        }
    }
}
