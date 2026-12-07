using System;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using NUnit.Framework;
using Offbeat.Server.Auth;

namespace Offbeat.Server.Tests
{
    [TestFixture]
    public class SignInTest
    {
        private const string unreachable = "Host=127.0.0.1;Port=1;Timeout=1;Database=none;Username=none;Password=none";

        /// <summary>osu!, as far as the server can tell.</summary>
        private sealed class FakeOsu : IOsuApi
        {
            public OsuUser User { get; set; } = new OsuUser(2, "peppy", "AU", 123_456);
            public bool Down { get; set; }
            public int Revoked { get; private set; }
            public string? LastCode { get; private set; }

            public Task<string> ExchangeCodeAsync(string code, CancellationToken cancellation)
            {
                LastCode = code;
                return Down ? Task.FromException<string>(new HttpRequestException("down")) : Task.FromResult("osu-token-" + code);
            }

            public Task<OsuUser> GetMeAsync(string accessToken, CancellationToken cancellation) => Task.FromResult(User);

            public Task RevokeAsync(string accessToken, CancellationToken cancellation)
            {
                Revoked++;
                return Task.CompletedTask;
            }
        }

        [Test]
        public void TestAuthorizeUrl()
        {
            var options = new ServerOptions { PublicUrl = "https://offbeat.test/", OsuClientId = "1234", OsuClientSecret = "x" };
            Assert.That(OsuApi.AuthorizeUrl(options, "s t"), Is.EqualTo(
                "https://osu.ppy.sh/oauth/authorize?client_id=1234&redirect_uri=https%3A%2F%2Foffbeat.test%2Fv1%2Fauth%2Fcallback&response_type=code&scope=identify&state=s%20t"));
        }

        [Test]
        public async Task TestNotConfigured()
        {
            await using var server = new ServerFactory(unreachable);
            using var client = server.CreateClient();
            var response = await client.PostAsync("/v1/auth/start", null);
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
        }

        [Test]
        public async Task TestUnauthenticated()
        {
            await using var server = new ServerFactory(unreachable);
            using var client = server.CreateClient();
            Assert.That((await client.GetAsync("/v1/me")).StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That((await client.PostAsync("/v1/auth/logout", null)).StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        }

        [Test]
        public async Task TestSignInRoundTrip()
        {
            using var db = new TestDatabase();
            var osu = new FakeOsu();
            await using var server = new ServerFactory(db.ConnectionString, migrate: true) { SignIn = true, Osu = osu };
            using var client = server.CreateClient();

            var start = await (await client.PostAsync("/v1/auth/start", null)).Content.ReadFromJsonAsync<StartResponse>();
            Assert.That(start!.AuthorizeUrl, Does.StartWith("https://osu.ppy.sh/oauth/authorize?client_id=1234"));
            string state = QueryHelpers.ParseQuery(new Uri(start.AuthorizeUrl).Query)["state"]!;

            Assert.That(await poll(client, start.LoginId), Is.EqualTo(new PollResponse("pending")));

            var page = await client.GetAsync($"/v1/auth/callback?code=abc&state={Uri.EscapeDataString(state)}");
            Assert.That(page.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(await page.Content.ReadAsStringAsync(), Does.Contain("Signed in as peppy"));
            Assert.That(osu.LastCode, Is.EqualTo("abc"));
            Assert.That(osu.Revoked, Is.EqualTo(1), "osu!'s token isn't kept");

            var done = await poll(client, start.LoginId);
            Assert.That(done.Status, Is.EqualTo("complete"));
            Assert.That(done.Player, Is.EqualTo(done.Player! with { OsuId = 2, Username = "peppy", Country = "AU", GlobalRank = 123_456 }));
            Assert.That(done.SessionToken, Has.Length.GreaterThan(40));

            var again = await client.PostAsJsonAsync("/v1/auth/poll", new PollRequest(start.LoginId));
            Assert.That(again.StatusCode, Is.EqualTo(HttpStatusCode.NotFound), "handed over once");

            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", done.SessionToken);
            var me = await client.GetFromJsonAsync<PlayerInfo>("/v1/me");
            Assert.That(me, Is.EqualTo(done.Player));

            Assert.That((await client.PostAsync("/v1/auth/logout", null)).StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
            Assert.That((await client.GetAsync("/v1/me")).StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized), "signed out");

            Assert.That(await scalar(db, "SELECT count(*) FROM sessions"), Is.Zero);
            Assert.That(await scalar(db, "SELECT count(*) FROM login_attempts"), Is.Zero);
        }

        [Test]
        public async Task TestSigningInAgainUpdatesThePlayer()
        {
            using var db = new TestDatabase();
            var osu = new FakeOsu();
            await using var server = new ServerFactory(db.ConnectionString, migrate: true) { SignIn = true, Osu = osu };
            using var client = server.CreateClient();

            var first = await signIn(client);
            osu.User = osu.User with { Username = "peppy2", GlobalRank = null };
            var second = await signIn(client);

            Assert.That(second.Id, Is.EqualTo(first.Id), "same osu! account, same player");
            Assert.That(second.Username, Is.EqualTo("peppy2"));
            Assert.That(second.GlobalRank, Is.Null);
            Assert.That(await scalar(db, "SELECT count(*) FROM sessions"), Is.EqualTo(2), "a session per sign-in");
        }

        [Test]
        public async Task TestCallbackRejectsUnknownStatesAndHandlesCancel()
        {
            using var db = new TestDatabase();
            var osu = new FakeOsu();
            await using var server = new ServerFactory(db.ConnectionString, migrate: true) { SignIn = true, Osu = osu };
            using var client = server.CreateClient();

            Assert.That((await client.GetAsync("/v1/auth/callback?code=abc&state=made-up")).StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(osu.LastCode, Is.Null, "never sent to osu!");

            var start = await (await client.PostAsync("/v1/auth/start", null)).Content.ReadFromJsonAsync<StartResponse>();
            string state = QueryHelpers.ParseQuery(new Uri(start!.AuthorizeUrl).Query)["state"]!;
            await client.GetAsync($"/v1/auth/callback?error=access_denied&state={Uri.EscapeDataString(state)}");

            var result = await poll(client, start.LoginId);
            Assert.That(result.Status, Is.EqualTo("failed"));
            Assert.That(result.Error, Does.Contain("cancelled"));
            Assert.That((await client.GetAsync($"/v1/auth/callback?code=abc&state={Uri.EscapeDataString(state)}")).StatusCode,
                Is.EqualTo(HttpStatusCode.BadRequest), "a state works once");
        }

        [Test]
        public async Task TestOsuDown()
        {
            using var db = new TestDatabase();
            var osu = new FakeOsu { Down = true };
            await using var server = new ServerFactory(db.ConnectionString, migrate: true) { SignIn = true, Osu = osu };
            using var client = server.CreateClient();

            var start = await (await client.PostAsync("/v1/auth/start", null)).Content.ReadFromJsonAsync<StartResponse>();
            string state = QueryHelpers.ParseQuery(new Uri(start!.AuthorizeUrl).Query)["state"]!;
            Assert.That((await client.GetAsync($"/v1/auth/callback?code=abc&state={Uri.EscapeDataString(state)}")).StatusCode, Is.EqualTo(HttpStatusCode.BadGateway));
            Assert.That((await poll(client, start.LoginId)).Status, Is.EqualTo("failed"));
        }

        [Test]
        public async Task TestBannedPlayersCantSignIn()
        {
            using var db = new TestDatabase();
            var osu = new FakeOsu();
            await using var server = new ServerFactory(db.ConnectionString, migrate: true) { SignIn = true, Osu = osu };
            using var client = server.CreateClient();

            var player = await signIn(client, out string token);
            await scalar(db, "UPDATE users SET banned = true RETURNING 0");

            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
            Assert.That((await client.GetAsync("/v1/me")).StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized), "existing session stops working");
            client.DefaultRequestHeaders.Authorization = null;

            var start = await (await client.PostAsync("/v1/auth/start", null)).Content.ReadFromJsonAsync<StartResponse>();
            string state = QueryHelpers.ParseQuery(new Uri(start!.AuthorizeUrl).Query)["state"]!;
            await client.GetAsync($"/v1/auth/callback?code=abc&state={Uri.EscapeDataString(state)}");
            Assert.That((await poll(client, start.LoginId)).Status, Is.EqualTo("failed"));
            Assert.That(player.Id, Is.GreaterThan(0));
        }

        [Test]
        public async Task TestStartIsRateLimited()
        {
            using var db = new TestDatabase();
            await using var server = new ServerFactory(db.ConnectionString, migrate: true) { SignIn = true, Osu = new FakeOsu() };
            using var client = server.CreateClient();

            for (int i = 0; i < 10; i++)
                Assert.That((await client.PostAsync("/v1/auth/start", null)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That((await client.PostAsync("/v1/auth/start", null)).StatusCode, Is.EqualTo(HttpStatusCode.TooManyRequests));
        }

        private static async Task<PollResponse> poll(HttpClient client, string loginId) =>
            (await (await client.PostAsJsonAsync("/v1/auth/poll", new PollRequest(loginId))).Content.ReadFromJsonAsync<PollResponse>())!;

        private static Task<PlayerInfo> signIn(HttpClient client) => signIn(client, out _);

        private static Task<PlayerInfo> signIn(HttpClient client, out string token)
        {
            var result = signInAsync(client).GetAwaiter().GetResult();
            token = result.SessionToken!;
            return Task.FromResult(result.Player!);
        }

        private static async Task<PollResponse> signInAsync(HttpClient client)
        {
            var start = await (await client.PostAsync("/v1/auth/start", null)).Content.ReadFromJsonAsync<StartResponse>();
            string state = QueryHelpers.ParseQuery(new Uri(start!.AuthorizeUrl).Query)["state"]!;
            await client.GetAsync($"/v1/auth/callback?code=abc&state={Uri.EscapeDataString(state)}");
            return await poll(client, start.LoginId);
        }

        private static async Task<long> scalar(TestDatabase db, string sql)
        {
            await using var connection = new NpgsqlConnection(db.ConnectionString);
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand(sql, connection);
            return Convert.ToInt64(await command.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture);
        }
    }
}
