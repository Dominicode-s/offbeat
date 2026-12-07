using System;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Offbeat.Game.Tests.Online
{
    /// <summary>Offbeat's server, as far as the client can tell: canned answers by path.</summary>
    public sealed class FakeServer : HttpMessageHandler
    {
        /// <summary>Answers to polls, in order; then "pending" forever.</summary>
        public ConcurrentQueue<string> Polls { get; } = new ConcurrentQueue<string>();

        public HttpStatusCode MeStatus { get; set; } = HttpStatusCode.OK;
        public bool Down { get; set; }
        public int SignOuts { get; private set; }
        public string? LastAuthorization { get; private set; }

        public const string ME = """{"id":7,"osuId":2,"username":"peppy","country":"AU","globalRank":123}""";

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (Down)
                return Task.FromException<HttpResponseMessage>(new HttpRequestException("down"));

            LastAuthorization = request.Headers.Authorization?.ToString();

            return Task.FromResult(request.RequestUri!.AbsolutePath switch
            {
                "/v1/auth/start" => json(HttpStatusCode.OK, """{"loginId":"L","authorizeUrl":"https://osu.ppy.sh/oauth/authorize?x","pollIntervalSeconds":1,"expiresInSeconds":600}"""),
                "/v1/auth/poll" => json(HttpStatusCode.OK, Polls.TryDequeue(out string? next) ? next : """{"status":"pending"}"""),
                "/v1/me" => MeStatus == HttpStatusCode.OK ? json(HttpStatusCode.OK, ME) : new HttpResponseMessage(MeStatus),
                "/v1/auth/logout" => signedOut(),
                _ => new HttpResponseMessage(HttpStatusCode.NotFound),
            });
        }

        public static string Complete(string token = "session-token") =>
            $$"""{"status":"complete","sessionToken":"{{token}}","player":{{ME}}}""";

        private HttpResponseMessage signedOut()
        {
            SignOuts++;
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        }

        private static HttpResponseMessage json(HttpStatusCode status, string body) =>
            new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    }
}
