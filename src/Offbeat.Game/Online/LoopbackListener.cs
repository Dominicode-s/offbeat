using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Offbeat.Game.Online
{
    /// <summary>
    /// Waits on a loopback port for the browser to come back from signing in: the server redirects it here with a one-time
    /// code (or what went wrong). Only this machine can connect, which is what makes the code safe to send this way.
    /// </summary>
    public sealed class LoopbackListener : IDisposable
    {
        public const string PATH = "/offbeat-sign-in";

        private readonly TcpListener listener = new TcpListener(IPAddress.Loopback, 0);

        public LoopbackListener()
        {
            listener.Start();
        }

        public int Port => ((IPEndPoint)listener.LocalEndpoint).Port;

        /// <summary>The query the browser brings (code=… or error=…). Anything else that connects is answered and ignored.</summary>
        public async Task<(string? Code, string? Error)> WaitAsync(CancellationToken cancellation)
        {
            while (true)
            {
                using var client = await listener.AcceptTcpClientAsync(cancellation).ConfigureAwait(false);
                client.ReceiveTimeout = 5000;
                await using var stream = client.GetStream();

                string? target = await readRequestTarget(stream, cancellation).ConfigureAwait(false);
                if (target == null || !target.StartsWith(PATH + "?", StringComparison.Ordinal))
                {
                    await respond(stream, "404 Not Found", "Not here.", cancellation).ConfigureAwait(false);
                    continue;
                }

                var query = System.Web.HttpUtility.ParseQueryString(target[(PATH.Length + 1)..]);
                string? code = query["code"], error = query["error"];

                await respond(stream, "200 OK", code != null
                    ? "Signed in. You can close this tab and go back to Offbeat."
                    : "Sign-in didn't finish. Go back to Offbeat to try again.", cancellation).ConfigureAwait(false);

                return (code, code == null ? error ?? "unknown" : null);
            }
        }

        public void Dispose() => listener.Stop();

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
