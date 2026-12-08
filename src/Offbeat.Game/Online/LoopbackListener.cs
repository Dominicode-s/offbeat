using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Offbeat.Game.Online
{
    /// <summary>
    /// Waits on a loopback port for the browser to come back from signing in: the server redirects it here with a one-time
    /// code (or what went wrong) and the tag this listener gave it. Only this machine can connect, which is what makes the
    /// code safe to send this way; the tag means a web page poking the port can't end the wait.
    /// </summary>
    public sealed class LoopbackListener : IDisposable
    {
        public const string PATH = "/offbeat-sign-in";

        /// <summary>How long one connection gets to send its request: an idle one (a browser's speculative socket) mustn't hold up the rest.</summary>
        public static readonly TimeSpan CONNECTION_TIMEOUT = TimeSpan.FromSeconds(5);

        private readonly TcpListener listener = new TcpListener(IPAddress.Loopback, 0);

        public LoopbackListener()
        {
            listener.Start();
            Tag = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        }

        public int Port => ((IPEndPoint)listener.LocalEndpoint).Port;

        /// <summary>Sent to the server when starting, and expected back on the return.</summary>
        public string Tag { get; }

        /// <summary>The return's code, or its error. Anything else that connects is answered and ignored.</summary>
        public async Task<(string? Code, string? Error)> WaitAsync(CancellationToken cancellation)
        {
            var result = new TaskCompletionSource<(string?, string?)>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var registration = cancellation.Register(() => result.TrySetCanceled(cancellation));

            // Each connection on its own, so one slow or idle one can't block the browser's.
            _ = Task.Run(async () =>
            {
                while (!cancellation.IsCancellationRequested && !result.Task.IsCompleted)
                {
                    TcpClient client;
                    try
                    {
                        client = await listener.AcceptTcpClientAsync(cancellation).ConfigureAwait(false);
                    }
                    catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException or SocketException)
                    {
                        return;
                    }

                    _ = handle(client, result, cancellation);
                }
            }, CancellationToken.None);

            return await result.Task.ConfigureAwait(false);
        }

        public void Dispose() => listener.Stop();

        private async Task handle(TcpClient client, TaskCompletionSource<(string?, string?)> result, CancellationToken cancellation)
        {
            using (client)
            using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
            {
                deadline.CancelAfter(CONNECTION_TIMEOUT);

                try
                {
                    await using var stream = client.GetStream();
                    string? target = await readRequestTarget(stream, deadline.Token).ConfigureAwait(false);

                    if (target == null || !target.StartsWith(PATH + "?", StringComparison.Ordinal))
                    {
                        await respond(stream, "404 Not Found", "Not here.", deadline.Token).ConfigureAwait(false);
                        return;
                    }

                    var query = System.Web.HttpUtility.ParseQueryString(target[(PATH.Length + 1)..]);
                    if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(query["tag"] ?? string.Empty), Encoding.ASCII.GetBytes(Tag)))
                    {
                        await respond(stream, "404 Not Found", "Not here.", deadline.Token).ConfigureAwait(false);
                        return;
                    }

                    string? code = query["code"], error = query["error"];
                    await respond(stream, "200 OK", code != null
                        ? "Signed in. You can close this tab and go back to Offbeat."
                        : "Sign-in didn't finish. Go back to Offbeat to try again.", deadline.Token).ConfigureAwait(false);

                    result.TrySetResult((code, code == null ? error ?? "unknown" : null));
                }
                catch (Exception e) when (e is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
                {
                    // That connection's problem (reset, idle, closed early); the wait goes on.
                }
            }
        }

        /// <summary>"GET /path?query HTTP/1.1" → "/path?query", reading at most a few KB.</summary>
        private static async Task<string?> readRequestTarget(NetworkStream stream, CancellationToken cancellation)
        {
            byte[] buffer = new byte[8192];
            int length = 0;

            while (length < buffer.Length)
            {
                int read = await stream.ReadAsync(buffer.AsMemory(length), cancellation).ConfigureAwait(false);
                if (read == 0)
                    break;
                length += read;
                if (Encoding.ASCII.GetString(buffer, 0, length).Contains("\r\n\r\n", StringComparison.Ordinal))
                    break;
            }

            string request = Encoding.ASCII.GetString(buffer, 0, length);
            string[] line = request.Split("\r\n")[0].Split(' ');
            return line.Length == 3 && line[0] == "GET" ? line[1] : null;
        }

        private static async Task respond(Stream stream, string status, string message, CancellationToken cancellation)
        {
            string body = "<!doctype html><meta charset=utf-8><title>Offbeat</title>"
                          + "<body style=\"font:16px system-ui;background:#131211;color:#ECE6DC;display:grid;place-items:center;height:90vh\">"
                          + $"<p>{WebUtility.HtmlEncode(message)}</p>";
            byte[] bytes = Encoding.UTF8.GetBytes(body);
            string head = $"HTTP/1.1 {status}\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\n\r\n";

            await stream.WriteAsync(Encoding.ASCII.GetBytes(head), cancellation).ConfigureAwait(false);
            await stream.WriteAsync(bytes, cancellation).ConfigureAwait(false);
        }
    }
}
