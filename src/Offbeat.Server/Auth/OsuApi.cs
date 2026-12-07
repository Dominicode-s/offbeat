using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Options;

namespace Offbeat.Server.Auth
{
    /// <summary>Who signed in, from osu!.</summary>
    /// <param name="Id">Their osu! user ID.</param>
    /// <param name="Username">Their osu! username.</param>
    /// <param name="CountryCode">Two-letter country code.</param>
    /// <param name="GlobalRank">Their osu!standard global rank, if they have one.</param>
    public sealed record OsuUser(long Id, string Username, string? CountryCode, int? GlobalRank);

    /// <summary>The parts of the osu! API v2 sign-in uses.</summary>
    public interface IOsuApi
    {
        /// <summary>Exchanges an authorization code for an access token.</summary>
        Task<string> ExchangeCodeAsync(string code, CancellationToken cancellation);

        /// <summary>The token's owner (GET /me, which needs the always-granted "identify" scope).</summary>
        Task<OsuUser> GetMeAsync(string accessToken, CancellationToken cancellation);

        /// <summary>Revokes the token: identity is all sign-in needs, so it's not kept.</summary>
        Task RevokeAsync(string accessToken, CancellationToken cancellation);
    }

    /// <summary>
    /// osu! API v2 over HTTP, as documented at https://osu.ppy.sh/docs (checked December 2026): authorization code grant,
    /// form-encoded token request, Bearer access tokens, GET /api/v2/me/osu, DELETE /api/v2/oauth/tokens/current.
    /// </summary>
    internal sealed class OsuApi : IOsuApi
    {
        public const string BASE_URL = "https://osu.ppy.sh";

        private readonly HttpClient http;
        private readonly ServerOptions options;

        public OsuApi(HttpClient http, IOptions<ServerOptions> options)
        {
            this.http = http;
            this.options = options.Value;
            http.BaseAddress ??= new Uri(BASE_URL);
            http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        }

        /// <summary>Where to send the player to sign in.</summary>
        public static string AuthorizeUrl(ServerOptions options, string state) =>
            $"{BASE_URL}/oauth/authorize?client_id={Uri.EscapeDataString(options.OsuClientId)}&redirect_uri={Uri.EscapeDataString(options.CallbackUrl)}"
            + $"&response_type=code&scope=identify&state={Uri.EscapeDataString(state)}";

        public async Task<string> ExchangeCodeAsync(string code, CancellationToken cancellation)
        {
            using var body = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["client_id"] = options.OsuClientId,
                ["client_secret"] = options.OsuClientSecret,
                ["code"] = code,
                ["grant_type"] = "authorization_code",
                ["redirect_uri"] = options.CallbackUrl,
            });

            using var response = await http.PostAsync(new Uri("/oauth/token", UriKind.Relative), body, cancellation).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            var token = await response.Content.ReadFromJsonAsync(OsuJsonContext.Default.TokenResponse, cancellation).ConfigureAwait(false);
            return token?.AccessToken ?? throw new HttpRequestException("osu! returned no access token.");
        }

        public async Task<OsuUser> GetMeAsync(string accessToken, CancellationToken cancellation)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri("/api/v2/me/osu", UriKind.Relative));
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

            using var response = await http.SendAsync(request, cancellation).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            var me = await response.Content.ReadFromJsonAsync(OsuJsonContext.Default.MeResponse, cancellation).ConfigureAwait(false)
                     ?? throw new HttpRequestException("osu! returned no user.");

            if (me.Id <= 0 || string.IsNullOrWhiteSpace(me.Username))
                throw new HttpRequestException("osu! returned an incomplete user.");

            return new OsuUser(me.Id, me.Username, me.CountryCode, me.Statistics?.GlobalRank);
        }

        public async Task RevokeAsync(string accessToken, CancellationToken cancellation)
        {
            using var request = new HttpRequestMessage(HttpMethod.Delete, new Uri("/api/v2/oauth/tokens/current", UriKind.Relative));
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            using var response = await http.SendAsync(request, cancellation).ConfigureAwait(false);
        }
    }

    internal sealed record TokenResponse([property: JsonPropertyName("access_token")] string? AccessToken);

    internal sealed record MeStatistics([property: JsonPropertyName("global_rank")] int? GlobalRank);

    internal sealed record MeResponse(
        [property: JsonPropertyName("id")] long Id,
        [property: JsonPropertyName("username")] string Username,
        [property: JsonPropertyName("country_code")] string? CountryCode,
        [property: JsonPropertyName("statistics")] MeStatistics? Statistics);

    [JsonSerializable(typeof(TokenResponse))]
    [JsonSerializable(typeof(MeResponse))]
    internal sealed partial class OsuJsonContext : JsonSerializerContext
    {
    }
}
