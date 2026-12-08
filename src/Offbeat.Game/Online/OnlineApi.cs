using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace Offbeat.Game.Online
{
    /// <summary>A player, as the server describes them.</summary>
    public sealed record Player(long Id, long OsuId, string Username, string? Country, int? GlobalRank);

    public sealed record SignInStart(string LoginId, string AuthorizeUrl, int ExpiresInSeconds);

    public sealed record SignInComplete(string SessionToken, Player Player);

    /// <summary>A drill with a leaderboard, as the server lists it.</summary>
    public sealed record RankedDrillInfo(long Id, string Title, System.Text.Json.JsonElement Spec, double OverallDifficulty)
    {
        /// <summary>The drill, or null if this client can't read it (from a newer server).</summary>
        public Offbeat.Core.Drills.DrillSpec? TryReadSpec()
        {
            try
            {
                return Offbeat.Core.Drills.DrillJson.Deserialize(Spec.GetRawText());
            }
            catch (FormatException)
            {
                return null;
            }
        }
    }

    /// <summary>This week's challenge: a ranked drill, and when its week ends.</summary>
    public sealed record Challenge(RankedDrillInfo Drill, DateTimeOffset StartsAt, DateTimeOffset EndsAt);

    /// <summary>One player's best run on a leaderboard.</summary>
    public sealed record BoardEntry(long Rank, Player Player, long RunId, double Accuracy, double KeyedAccuracy, double UnstableRate,
                                    double TapsPerSecond, double TopBpm, double TopSetUnstableRate, DateTimeOffset SubmittedAt);

    /// <summary>A page of a leaderboard, and where the viewer stands on it.</summary>
    public sealed record Board(long DrillId, string Title, string Scope, string? Filter, int Page, int PageSize, long Total, IReadOnlyList<BoardEntry> Entries, BoardEntry? Me);

    /// <summary>What the server made of a submitted run: "ok", or "flagged" (kept for a person to review).</summary>
    public sealed record SubmittedRun(long RunId, string Status, IReadOnlyList<string> Flags, double Accuracy, double UnstableRate, double TapsPerSecond, double TopBpm);

    public sealed record PublishedPlanInfo(string Code);

    /// <summary>A leaderboard run's tap log (base64), to race as a ghost.</summary>
    public sealed record RunLogInfo(long RunId, long DrillId, string Player, double OverallDifficulty, bool Completed, string Log);

    /// <summary>A published plan as the server gives it: read it with <see cref="ReadPlan"/>, which checks it.</summary>
    public sealed record SharedPlanInfo(string Code, System.Text.Json.JsonElement Plan, string Author, DateTimeOffset PublishedAt)
    {
        /// <exception cref="FormatException">It isn't a plan this Offbeat can use.</exception>
        public Offbeat.Core.Training.TrainingPlan ReadPlan() => Offbeat.Core.Training.PlanJson.Deserialize(Plan.GetRawText());
    }

    /// <summary>The server couldn't be used: unreachable, refused, or answered something unexpected.</summary>
    public sealed class OnlineException : Exception
    {
        public OnlineException(string message, Exception? inner = null)
            : base(message, inner)
        {
        }

        public OnlineException()
        {
        }

        public OnlineException(string message)
            : base(message)
        {
        }

        /// <summary>The server said the session isn't (or is no longer) valid.</summary>
        public bool Unauthorised { get; init; }

        /// <summary>Trying again won't help: the server refused it (400), the client is too old, or it's gone.</summary>
        public bool Permanent { get; init; }
    }

    /// <summary>Offbeat's server's API (see docs/server.md).</summary>
    public sealed class OnlineApi : IDisposable
    {
        private readonly HttpClient http;

        public OnlineApi(Uri server, HttpMessageHandler? handler = null)
        {
            ArgumentNullException.ThrowIfNull(server);
            http = handler == null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
            http.BaseAddress = server;
            http.Timeout = TimeSpan.FromSeconds(15);
            http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Offbeat", typeof(OnlineApi).Assembly.GetName().Version?.ToString(3) ?? "0"));
        }

        /// <summary>
        /// The server address a player typed, if usable: https, or http only to this machine (for running a server locally).
        /// </summary>
        public static Uri? ParseServer(string? text)
        {
            if (!Uri.TryCreate(text?.Trim(), UriKind.Absolute, out var uri) || uri.Query.Length > 0 || uri.Fragment.Length > 0)
                return null;

            bool local = uri.IsLoopback;
            if (uri.Scheme != Uri.UriSchemeHttps && !(uri.Scheme == Uri.UriSchemeHttp && local))
                return null;

            return new Uri(uri.GetLeftPart(UriPartial.Path).TrimEnd('/') + "/");
        }

        /// <summary>Starts a sign-in that will come back to <paramref name="port"/> (a <see cref="LoopbackListener"/>'s).</summary>
        public Task<SignInStart> StartSignInAsync(int port, string returnTag, CancellationToken cancellation) =>
            send(new HttpRequestMessage(HttpMethod.Post, "v1/auth/start") { Content = JsonContent.Create(new StartBody(port, returnTag), OnlineJsonContext.Default.StartBody) },
                OnlineJsonContext.Default.SignInStart, cancellation);

        /// <summary>Finishes it with the code the browser brought back.</summary>
        public Task<SignInComplete> CompleteSignInAsync(string loginId, string code, CancellationToken cancellation) =>
            send(new HttpRequestMessage(HttpMethod.Post, "v1/auth/complete") { Content = JsonContent.Create(new CompleteBody(loginId, code), OnlineJsonContext.Default.CompleteBody) },
                OnlineJsonContext.Default.SignInComplete, cancellation);

        public Task<List<RankedDrillInfo>> RankedDrillsAsync(CancellationToken cancellation) =>
            send(new HttpRequestMessage(HttpMethod.Get, "v1/drills/ranked"), OnlineJsonContext.Default.ListRankedDrillInfo, cancellation);

        /// <summary>Submits a run's raw record. The server re-scores it; nothing computed here is sent.</summary>
        /// <returns>The server's result, or null if it already had this run.</returns>
        public async Task<SubmittedRun?> SubmitRunAsync(string session, long drillId, double od, bool completed, byte[] log, string clientVersion,
                                                       CancellationToken cancellation)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, "v1/runs")
            {
                Content = JsonContent.Create(new SubmitBody(drillId, od, completed, clientVersion, Convert.ToBase64String(log)), OnlineJsonContext.Default.SubmitBody),
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session);

            try
            {
                return await send(request, OnlineJsonContext.Default.SubmittedRun, cancellation, conflictIsNull: true).ConfigureAwait(false);
            }
            catch (OnlineException e) when (e.Message == already)
            {
                return null;
            }
        }

        public Task<Challenge> CurrentChallengeAsync(CancellationToken cancellation) =>
            send(new HttpRequestMessage(HttpMethod.Get, "v1/challenges/current"), OnlineJsonContext.Default.Challenge, cancellation);

        /// <summary>A page of a ranked drill's leaderboard ("global", "country", "bracket" or "friends").</summary>
        public Task<Board> LeaderboardAsync(long drillId, string scope, int page, string? session, CancellationToken cancellation)
        {
            var request = new HttpRequestMessage(HttpMethod.Get, $"v1/leaderboards/{drillId}?scope={Uri.EscapeDataString(scope)}&page={page}");
            if (session != null)
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session);
            return send(request, OnlineJsonContext.Default.Board, cancellation);
        }

        /// <summary>The players you follow.</summary>
        public Task<List<Player>> FriendsAsync(string session, CancellationToken cancellation)
        {
            var request = new HttpRequestMessage(HttpMethod.Get, "v1/friends");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session);
            return send(request, OnlineJsonContext.Default.ListPlayer, cancellation);
        }

        /// <summary>Follows (or stops following) a player, for the friends leaderboard.</summary>
        public async Task SetFollowingAsync(string session, long playerId, bool follow, CancellationToken cancellation)
        {
            using var request = new HttpRequestMessage(follow ? HttpMethod.Put : HttpMethod.Delete, $"v1/friends/{playerId}");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session);

            try
            {
                using var response = await http.SendAsync(request, cancellation).ConfigureAwait(false);
                if (response.StatusCode == HttpStatusCode.Unauthorized)
                    throw new OnlineException("Your session has ended. Sign in again.") { Unauthorised = true };
                if (!response.IsSuccessStatusCode)
                    throw new OnlineException($"The server answered {(int)response.StatusCode}.");
            }
            catch (HttpRequestException e)
            {
                throw new OnlineException("Couldn't reach the server.", e);
            }
        }

        /// <summary>A leaderboard run's taps.</summary>
        public Task<RunLogInfo> RunLogAsync(long runId, CancellationToken cancellation) =>
            send(new HttpRequestMessage(HttpMethod.Get, $"v1/runs/{runId}/log"), OnlineJsonContext.Default.RunLogInfo, cancellation);

        /// <summary>Publishes a plan, returning its short code.</summary>
        public Task<PublishedPlanInfo> PublishPlanAsync(string session, Offbeat.Core.Training.TrainingPlan plan, CancellationToken cancellation)
        {
            using var json = System.Text.Json.JsonDocument.Parse(Offbeat.Core.Training.PlanJson.Serialize(Offbeat.Core.Training.PlanShare.WithoutSeeds(plan)));
            var request = new HttpRequestMessage(HttpMethod.Post, "v1/plans")
            {
                Content = JsonContent.Create(new PublishBody(json.RootElement.Clone()), OnlineJsonContext.Default.PublishBody),
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session);
            return send(request, OnlineJsonContext.Default.PublishedPlanInfo, cancellation);
        }

        /// <summary>A published plan, by its code.</summary>
        public Task<SharedPlanInfo> SharedPlanAsync(string code, CancellationToken cancellation) =>
            send(new HttpRequestMessage(HttpMethod.Get, $"v1/plans/{Uri.EscapeDataString(code)}"), OnlineJsonContext.Default.SharedPlanInfo, cancellation);

        public Task<Player> MeAsync(string session, CancellationToken cancellation)
        {
            var request = new HttpRequestMessage(HttpMethod.Get, "v1/me");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session);
            return send(request, OnlineJsonContext.Default.Player, cancellation);
        }

        public async Task SignOutAsync(string session, CancellationToken cancellation)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "v1/auth/logout");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session);
            using var response = await http.SendAsync(request, cancellation).ConfigureAwait(false);
        }

        public void Dispose() => http.Dispose();

        /// <summary>The server's own explanation (RFC 7807 problem details' "detail"), if it gave one.</summary>
        private static async Task<string?> problemDetail(HttpResponseMessage response, CancellationToken cancellation)
        {
            try
            {
                string body = await response.Content.ReadAsStringAsync(cancellation).ConfigureAwait(false);
                using var json = System.Text.Json.JsonDocument.Parse(body);
                return json.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object
                       && json.RootElement.TryGetProperty("detail", out var detail) && detail.ValueKind == System.Text.Json.JsonValueKind.String
                       && detail.GetString() is { Length: > 0 and < 300 } text
                    ? text
                    : null;
            }
            catch (System.Text.Json.JsonException)
            {
                return null;
            }
        }

        private const string already = "already submitted";

        private async Task<T> send<T>(HttpRequestMessage request, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type, CancellationToken cancellation,
                                      bool conflictIsNull = false)
        {
            try
            {
                using (request)
                using (var response = await http.SendAsync(request, cancellation).ConfigureAwait(false))
                {
                    if (response.StatusCode == HttpStatusCode.Unauthorized)
                        throw new OnlineException("Your session has ended. Sign in again.") { Unauthorised = true };
                    if (response.StatusCode == HttpStatusCode.ServiceUnavailable)
                        throw new OnlineException(await problemDetail(response, cancellation).ConfigureAwait(false) ?? "The server can't do that right now (sign-in may not be set up on it).");
                    if (response.StatusCode == HttpStatusCode.TooManyRequests)
                        throw new OnlineException(await problemDetail(response, cancellation).ConfigureAwait(false) ?? "Too many tries. Wait a minute and try again.");
                    if (conflictIsNull && response.StatusCode == HttpStatusCode.Conflict)
                        throw new OnlineException(already);
                    if (response.StatusCode == HttpStatusCode.UpgradeRequired)
                        throw new OnlineException("This version of Offbeat is too old to submit runs. Update it.") { Permanent = true };
                    if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.RequestEntityTooLarge)
                        throw new OnlineException(await problemDetail(response, cancellation).ConfigureAwait(false) ?? "The server doesn't take that (any more).") { Permanent = true };
                    if (response.StatusCode == HttpStatusCode.BadRequest)
                        throw new OnlineException(await problemDetail(response, cancellation).ConfigureAwait(false) ?? "The server didn't accept that.") { Permanent = true };
                    if (!response.IsSuccessStatusCode)
                        throw new OnlineException($"The server answered {(int)response.StatusCode}.");

                    return await response.Content.ReadFromJsonAsync(type, cancellation).ConfigureAwait(false)
                           ?? throw new OnlineException("The server answered nothing.");
                }
            }
            catch (HttpRequestException e)
            {
                throw new OnlineException("Couldn't reach the server.", e);
            }
            catch (TaskCanceledException e) when (!cancellation.IsCancellationRequested)
            {
                throw new OnlineException("The server took too long to answer.", e);
            }
            catch (System.Text.Json.JsonException e)
            {
                throw new OnlineException("The server answered something unexpected.", e);
            }
        }
    }

    internal sealed record StartBody(int Port, string ReturnTag);

    internal sealed record CompleteBody(string LoginId, string Code);

    internal sealed record PublishBody(System.Text.Json.JsonElement Plan);

    internal sealed record SubmitBody(long DrillId, double OverallDifficulty, bool Completed, string ClientVersion, string Log);

    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
    [JsonSerializable(typeof(Player))]
    [JsonSerializable(typeof(SignInStart))]
    [JsonSerializable(typeof(SignInComplete))]
    [JsonSerializable(typeof(StartBody))]
    [JsonSerializable(typeof(PublishBody))]
    [JsonSerializable(typeof(RunLogInfo))]
    [JsonSerializable(typeof(PublishedPlanInfo))]
    [JsonSerializable(typeof(SharedPlanInfo))]
    [JsonSerializable(typeof(CompleteBody))]
    [JsonSerializable(typeof(SubmitBody))]
    [JsonSerializable(typeof(SubmittedRun))]
    [JsonSerializable(typeof(List<RankedDrillInfo>))]
    [JsonSerializable(typeof(Board))]
    [JsonSerializable(typeof(Challenge))]
    [JsonSerializable(typeof(List<Player>))]
    internal sealed partial class OnlineJsonContext : JsonSerializerContext
    {
    }
}
