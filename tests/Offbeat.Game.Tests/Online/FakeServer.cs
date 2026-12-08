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
        /// <summary>A board of two, with the viewer (player 7) 120th, off the page.</summary>
        public const string BOARD = """
            {"drillId":3,"title":"Stream","scope":"global","filter":null,"page":1,"pageSize":50,"total":120,
             "entries":[
               {"rank":1,"player":{"id":1,"osuId":11,"username":"best","country":"KR","globalRank":5},"runId":10,"accuracy":1,"keyedAccuracy":1,"unstableRate":60,"tapsPerSecond":0,"topBpm":0,"topSetUnstableRate":0,"submittedAt":"2026-12-01T10:00:00Z"},
               {"rank":2,"player":{"id":2,"osuId":12,"username":"second","country":"GB","globalRank":50},"runId":11,"accuracy":0.99,"keyedAccuracy":0.99,"unstableRate":70,"tapsPerSecond":0,"topBpm":0,"topSetUnstableRate":0,"submittedAt":"2026-12-02T10:00:00Z"}],
             "me":{"rank":120,"player":{"id":7,"osuId":2,"username":"peppy","country":"AU","globalRank":123},"runId":99,"accuracy":0.9,"keyedAccuracy":0.9,"unstableRate":120,"tapsPerSecond":0,"topBpm":0,"topSetUnstableRate":0,"submittedAt":"2026-12-03T10:00:00Z"}}
            """;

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

        /// <summary>The ranked stream the fake server lists (drill 3, OD 8).</summary>
        public static readonly Offbeat.Core.Drills.StreamDrill RANKED = new Offbeat.Core.Drills.StreamDrill { Seed = 0, Bpm = 120, Notes = 32 };

        /// <summary>This week's challenge (drill 5).</summary>
        public static readonly Offbeat.Core.Drills.RhythmDrill CHALLENGE = new Offbeat.Core.Drills.RhythmDrill { Seed = 42, Bpm = 150, Beats = 16 };

        public DateTimeOffset ChallengeEnds { get; set; } = DateTimeOffset.UtcNow.AddDays(3).AddHours(1);

        public HttpStatusCode RunsStatus { get; set; } = HttpStatusCode.Created;
        public string RunStatus { get; set; } = "ok";
        public int Submitted { get; private set; }

        /// <summary>Players followed via the API.</summary>
        public System.Collections.Generic.HashSet<long> Following { get; } = new System.Collections.Generic.HashSet<long>();

        /// <summary>The code plans are published under.</summary>
        public const string PLAN_CODE = "ABCD2345";

        /// <summary>The last plan published (its JSON), which is also what fetching <see cref="PLAN_CODE"/> returns.</summary>
        public string? PublishedPlan { get; set; }

        /// <summary>The last leaderboard query string.</summary>
        public string? LastBoardQuery { get; private set; }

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

                case "/v1/drills/ranked":
                    return json(HttpStatusCode.OK, "[{\"id\":3,\"title\":\"Stream\",\"spec\":" + Offbeat.Core.Drills.DrillJson.Serialize(RANKED) + ",\"overallDifficulty\":8}]");

                case "/v1/runs":
                    Submitted++;
                    return RunsStatus == HttpStatusCode.Created
                        ? json(HttpStatusCode.Created, "{\"runId\":" + Submitted + ",\"status\":\"" + RunStatus + "\",\"flags\":[],\"accuracy\":1,\"unstableRate\":50,\"tapsPerSecond\":0,\"topBpm\":0}")
                        : RunsStatus == HttpStatusCode.BadRequest
                            ? json(HttpStatusCode.BadRequest, "{\"title\":\"Bad Request\",\"status\":400,\"detail\":\"Nothing was played.\"}")
                            : new HttpResponseMessage(RunsStatus);

                case var board when board.StartsWith("/v1/leaderboards/", StringComparison.Ordinal):
                    LastBoardQuery = request.RequestUri.Query;
                    return json(HttpStatusCode.OK, BOARD.Replace("\"drillId\":3", "\"drillId\":" + board["/v1/leaderboards/".Length..], StringComparison.Ordinal));

                case var runLog when runLog.StartsWith("/v1/runs/", StringComparison.Ordinal) && runLog.EndsWith("/log", StringComparison.Ordinal):
                {
                    var chart = RANKED.Generate();
                    var played = new Offbeat.Core.Drills.DrillRun(RANKED, 8, new[]
                    {
                        new Offbeat.Core.Drills.DrillSetRun(0, chart, Offbeat.Core.Drills.DrillJudge.Replay(chart, new Offbeat.Core.Drills.HitWindows(8),
                            System.Linq.Enumerable.Select(chart.Notes, n => new Offbeat.Core.Drills.DrillTap(n.TimeNanos, (Offbeat.Core.Drills.TapKey)(n.Index % 2))))),
                    }, true);
                    string runId = runLog["/v1/runs/".Length..^"/log".Length];
                    return json(HttpStatusCode.OK, $$"""{"runId":{{runId}},"drillId":3,"player":"second","overallDifficulty":8,"completed":true,"log":"{{Convert.ToBase64String(Offbeat.Core.Drills.DrillLog.Write(played))}}"}""");
                }

                case "/v1/challenges/current":
                    return json(HttpStatusCode.OK, "{\"drill\":{\"id\":5,\"title\":\"Weekly challenge\",\"spec\":" + Offbeat.Core.Drills.DrillJson.Serialize(CHALLENGE)
                                                   + ",\"overallDifficulty\":8},\"startsAt\":\"2026-12-07T00:00:00Z\",\"endsAt\":\"" + ChallengeEnds.ToString("O") + "\"}");

                case "/v1/friends":
                    return json(HttpStatusCode.OK, "[]");

                case var path when path.StartsWith("/v1/friends/", StringComparison.Ordinal):
                    long id = long.Parse(path["/v1/friends/".Length..], System.Globalization.CultureInfo.InvariantCulture);
                    if (request.Method == HttpMethod.Put)
                        Following.Add(id);
                    else
                        Following.Remove(id);
                    return new HttpResponseMessage(HttpStatusCode.NoContent);

                case "/v1/plans" when request.Method == HttpMethod.Post:
                    PublishedPlan = JsonDocument.Parse(body).RootElement.GetProperty("plan").GetRawText();
                    return json(HttpStatusCode.OK, $$"""{"code":"{{PLAN_CODE}}"}""");

                case "/v1/plans/" + PLAN_CODE when PublishedPlan != null:
                    return json(HttpStatusCode.OK, $$"""{"code":"{{PLAN_CODE}}","plan":{{PublishedPlan}},"author":"peppy","publishedAt":"2026-12-08T10:00:00Z"}""");

                case var plan when plan.StartsWith("/v1/plans/", StringComparison.Ordinal):
                    return json(HttpStatusCode.NotFound, "{\"title\":\"Not Found\",\"status\":404,\"detail\":\"No plan has that code.\"}");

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
