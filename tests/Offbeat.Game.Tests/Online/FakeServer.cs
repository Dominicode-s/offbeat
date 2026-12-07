using System;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Offbeat.Game.Tests.Online
{
    /// <summary>Offbeat's server, as far as the client can tell: canned answers by path.</summary>
    public sealed class FakeServer : HttpMessageHandler
    {
        public const string CODE = "the-code";
        public const string ME = """{"id":7,"osuId":2,"username":"peppy","country":"AU","globalRank":123}""";

        public HttpStatusCode MeStatus { get; set; } = HttpStatusCode.OK;
        public bool Down { get; set; }
        public int SignOuts { get; private set; }
        public string? LastAuthorization { get; private set; }

        /// <summary>The loopback port the client asked to come back to.</summary>
        public int? Port { get; private set; }

        /// <summary>The tag it'll know the return by.</summary>
        public string? Tag { get; private set; }

        public string AuthorizeUrl { get; set; } = "https://osu.ppy.sh/oauth/authorize?x";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (Down)
                throw new HttpRequestException("down");

            LastAuthorization = request.Headers.Authorization?.ToString();
            string body = request.Content == null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

            switch (request.RequestUri!.AbsolutePath)
            {
                case "/v1/auth/start":
                    Port = JsonDocument.Parse(body).RootElement.GetProperty("port").GetInt32();
                    Tag = JsonDocument.Parse(body).RootElement.GetProperty("returnTag").GetString();
                    return json(HttpStatusCode.OK, $$"""{"loginId":"L","authorizeUrl":"{{AuthorizeUrl}}","expiresInSeconds":600}""");

                case "/v1/auth/complete":
                    return JsonDocument.Parse(body).RootElement.GetProperty("code").GetString() == CODE
                        ? json(HttpStatusCode.OK, $$"""{"sessionToken":"session-token","player":{{ME}}}""")
                        : new HttpResponseMessage(HttpStatusCode.BadRequest);

                case "/v1/me":
                    return MeStatus == HttpStatusCode.OK ? json(HttpStatusCode.OK, ME) : new HttpResponseMessage(MeStatus);

                case "/v1/auth/logout":
                    SignOuts++;
                    return new HttpResponseMessage(HttpStatusCode.NoContent);

                default:
                    return new HttpResponseMessage(HttpStatusCode.NotFound);
            }
        }

        /// <summary>The browser coming back to the client after osu!, as the real server would send it.</summary>
        public async Task<string> BrowserReturnsAsync(string query)
        {
            using var browser = new HttpClient();
            // ConfigureAwait(false): tests block on this from the update thread, which has its own synchronisation context.
            return await browser.GetStringAsync(new Uri($"http://127.0.0.1:{Port}/offbeat-sign-in?tag={Tag}&{query}")).ConfigureAwait(false);
        }

        private static HttpResponseMessage json(HttpStatusCode status, string body) =>
            new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    }
}
