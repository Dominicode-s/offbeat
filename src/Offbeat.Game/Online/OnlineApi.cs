using System;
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

    public sealed record SignInStart(string LoginId, string AuthorizeUrl, int PollIntervalSeconds, int ExpiresInSeconds);

    /// <summary>"pending", "complete" (with the session token and player) or "failed"/"expired" (with why).</summary>
    public sealed record SignInPoll(string Status, string? SessionToken = null, Player? Player = null, string? Error = null);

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

        public Task<SignInStart> StartSignInAsync(CancellationToken cancellation) =>
            send(new HttpRequestMessage(HttpMethod.Post, "v1/auth/start"), OnlineJsonContext.Default.SignInStart, cancellation);

        public async Task<SignInPoll> PollSignInAsync(string loginId, CancellationToken cancellation)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, "v1/auth/poll") { Content = JsonContent.Create(new PollBody(loginId), OnlineJsonContext.Default.PollBody) };

            try
            {
                return await send(request, OnlineJsonContext.Default.SignInPoll, cancellation, allowNotFound: true).ConfigureAwait(false);
            }
            catch (OnlineException e) when (e.Message == not_found)
            {
                return new SignInPoll("expired", Error: "The sign-in expired. Try again.");
            }
        }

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

        private const string not_found = "not found";

        private async Task<T> send<T>(HttpRequestMessage request, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type, CancellationToken cancellation,
                                      bool allowNotFound = false)
        {
            try
            {
                using (request)
                using (var response = await http.SendAsync(request, cancellation).ConfigureAwait(false))
                {
                    if (response.StatusCode == HttpStatusCode.Unauthorized)
                        throw new OnlineException("Your session has ended. Sign in again.") { Unauthorised = true };
                    if (allowNotFound && response.StatusCode == HttpStatusCode.NotFound)
                        throw new OnlineException(not_found);
                    if (response.StatusCode == HttpStatusCode.ServiceUnavailable)
                        throw new OnlineException("The server can't do that right now (sign-in may not be set up on it).");
                    if (response.StatusCode == HttpStatusCode.TooManyRequests)
                        throw new OnlineException("Too many tries. Wait a minute and try again.");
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

    internal sealed record PollBody(string LoginId);

    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
    [JsonSerializable(typeof(Player))]
    [JsonSerializable(typeof(SignInStart))]
    [JsonSerializable(typeof(SignInPoll))]
    [JsonSerializable(typeof(PollBody))]
    internal sealed partial class OnlineJsonContext : JsonSerializerContext
    {
    }
}
