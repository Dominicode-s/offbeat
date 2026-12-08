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
        public const int OP_PING = 3;
        public const int OP_PONG = 4;

        /// <summary>How long to wait for Discord to answer.</summary>
        public static readonly TimeSpan ANSWER_TIMEOUT = TimeSpan.FromSeconds(5);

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

        /// <param name="clientId">The Discord application's id (public: it's in every client).</param>
        /// <param name="pipePrefix">The pipe name before its number (tests use their own).</param>
        public DiscordPresence(string clientId, string pipePrefix = "discord-ipc-")
        {
            this.clientId = clientId ?? throw new ArgumentNullException(nameof(clientId));
            this.pipePrefix = pipePrefix;
            worker = Task.Run(() => runAsync(stopping.Token));
        }

        private int connected, sent;

        /// <summary>Whether it's connected to Discord now (for tests).</summary>
        public bool Connected => Volatile.Read(ref connected) != 0;

        /// <summary>Updates sent and acknowledged (for tests).</summary>
        public int Sent => Volatile.Read(ref sent);

        public void Show(PresenceActivity? activity)
        {
            lock (gate)
            {
                wanted = activity;
            }

            signal();
        }

        /// <summary>Wakes the worker (once: more signals while it's awake add nothing).</summary>
        private void signal()
        {
            try
            {
                if (changed.CurrentCount == 0)
                    changed.Release();
            }
            catch (SemaphoreFullException)
            {
                // Signalled in the meantime.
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
                        signal();
                        await Task.Delay(RETRY_INTERVAL, cancellation).ConfigureAwait(false);
                        continue;
                    }

                    Volatile.Write(ref connected, 1);
                    signal(); // send what's wanted straight away
                    while (!cancellation.IsCancellationRequested)
                    {
                        await changed.WaitAsync(cancellation).ConfigureAwait(false);

                        PresenceActivity? activity;
                        lock (gate)
                            activity = wanted;

                        string nonce = Guid.NewGuid().ToString();
                        await WriteFrameAsync(pipe, OP_FRAME, Encoding.UTF8.GetBytes(SetActivityJson(activity, Environment.ProcessId, nonce)), cancellation)
                            .ConfigureAwait(false);

                        var (op, payload) = await AnswerAsync(pipe, cancellation).ConfigureAwait(false);
                        if (op == OP_CLOSE)
                        {
                            osu.Framework.Logging.Logger.Log($"Discord closed the connection: {Encoding.UTF8.GetString(payload)}");
                            break;
                        }

                        if (IsError(payload))
                            osu.Framework.Logging.Logger.Log($"Discord refused the status: {Encoding.UTF8.GetString(payload)}");
                        else
                            Interlocked.Increment(ref sent);

                        await Task.Delay(MIN_INTERVAL, cancellation).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception e)
                {
                    // Discord closed, answered nonsense or went quiet (or anything unforeseen): start over, later. Never let the
                    // worker die, or presence would be gone for the session.
                    osu.Framework.Logging.Logger.Log($"Discord presence: {e.GetType().Name}: {e.Message}");
                }

                Volatile.Write(ref connected, 0);
                signal();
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

                    var (op, payload) = await AnswerAsync(pipe, cancellation).ConfigureAwait(false);
                    if (op == OP_FRAME)
                        return pipe;
                    osu.Framework.Logging.Logger.Log($"Discord refused the handshake: {Encoding.UTF8.GetString(payload)}");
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

        /// <summary>The next answer (a frame or a close), answering any pings on the way, within <see cref="ANSWER_TIMEOUT"/>.</summary>
        public static async Task<(int Op, byte[] Payload)> AnswerAsync(Stream pipe, CancellationToken cancellation)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            timeout.CancelAfter(ANSWER_TIMEOUT);
            try
            {
                while (true)
                {
                    var (op, payload) = await ReadFrameAsync(pipe, timeout.Token).ConfigureAwait(false);
                    if (op == OP_PING)
                    {
                        await WriteFrameAsync(pipe, OP_PONG, payload, timeout.Token).ConfigureAwait(false);
                        continue;
                    }

                    if (op is OP_FRAME or OP_CLOSE)
                        return (op, payload);
                }
            }
            catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
            {
                throw new TimeoutException("Discord didn't answer.");
            }
        }

        /// <summary>Whether an answer is Discord's ERROR event.</summary>
        public static bool IsError(byte[] payload)
        {
            try
            {
                using var json = JsonDocument.Parse(payload);
                return json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty("evt", out var evt)
                                                                         && evt.ValueKind == JsonValueKind.String && evt.GetString() == "ERROR";
            }
            catch (JsonException)
            {
                return true;
            }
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
                        json.WriteNumber("start", since.ToUnixTimeMilliseconds());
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
