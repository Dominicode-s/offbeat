using System;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.WebUtilities;
using Npgsql;
using NUnit.Framework;
using Offbeat.Server.Auth;

namespace Offbeat.Server.Tests
{
    [TestFixture]
    public class SignInTest
    {
        private const string unreachable = "Host=127.0.0.1;Port=1;Timeout=1;Database=none;Username=none;Password=none";
        private const int port = 51234;

        /// <summary>osu!, as far as the server can tell.</summary>
        private sealed class FakeOsu : IOsuApi
        {
            public OsuUser User { get; set; } = new OsuUser(2, "peppy", "AU", 123_456);
            public Exception? Failure { get; set; }
            public int Revoked { get; private set; }
            public int Exchanges { get; private set; }

            public Task<string> ExchangeCodeAsync(string code, CancellationToken cancellation)
            {
                Exchanges++;
                return Failure != null ? Task.FromException<string>(Failure) : Task.FromResult("osu-token-" + code);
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
            var response = await client.PostAsJsonAsync("/v1/auth/start", new StartRequest(port, "tag"));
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
            using var client = browser(server);

            var start = await startAsync(client);
            Assert.That(start.AuthorizeUrl, Does.StartWith("https://osu.ppy.sh/oauth/authorize?client_id=1234"));

            // osu! sends the browser back; the server sends it on to the client's loopback port with a code.
            var back = await client.GetAsync($"/v1/auth/callback?code=abc&state={stateOf(start)}");
            Assert.That(back.StatusCode, Is.EqualTo(HttpStatusCode.Redirect));
            Assert.That(back.Headers.Location!.GetLeftPart(UriPartial.Path), Is.EqualTo($"http://127.0.0.1:{port}/offbeat-sign-in"));
            Assert.That(QueryHelpers.ParseQuery(back.Headers.Location.Query)["tag"].ToString(), Is.EqualTo("tag"), "the client's tag, so it knows the return");
            string code = QueryHelpers.ParseQuery(back.Headers.Location.Query)["code"]!;
            Assert.That(osu.Revoked, Is.EqualTo(1), "osu!'s token isn't kept");

            var done = await (await client.PostAsJsonAsync("/v1/auth/complete", new CompleteRequest(start.LoginId, code))).Content.ReadFromJsonAsync<CompleteResponse>();
            Assert.That(done!.Player, Is.EqualTo(done.Player with { OsuId = 2, Username = "peppy", Country = "AU", GlobalRank = 123_456 }));
            Assert.That(done.SessionToken, Has.Length.GreaterThan(40));

            Assert.That((await client.PostAsJsonAsync("/v1/auth/complete", new CompleteRequest(start.LoginId, code))).StatusCode,
                Is.EqualTo(HttpStatusCode.BadRequest), "once only");

            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", done.SessionToken);
            Assert.That(await client.GetFromJsonAsync<PlayerInfo>("/v1/me"), Is.EqualTo(done.Player));
            Assert.That((await client.PostAsync("/v1/auth/logout", null)).StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
            Assert.That((await client.GetAsync("/v1/me")).StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized), "signed out");
        }

        [Test]
        public async Task TestSomeoneElsesLinkGivesThemNothing()
        {
            // An attacker starts a sign-in and gets a player to follow the link. The code goes to the player's own loopback
            // port; holding only the login ID, the attacker can't complete it.
            using var db = new TestDatabase();
            await using var server = new ServerFactory(db.ConnectionString, migrate: true) { SignIn = true, Osu = new FakeOsu() };
            using var attacker = browser(server);
            using var victim = browser(server);

            var start = await startAsync(attacker);
            await victim.GetAsync($"/v1/auth/callback?code=abc&state={stateOf(start)}");

            Assert.That((await attacker.PostAsJsonAsync("/v1/auth/complete", new CompleteRequest(start.LoginId, "guess"))).StatusCode,
                Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(await scalar(db, "SELECT count(*) FROM sessions"), Is.Zero);
        }

        [Test]
        public async Task TestCallbacksWorkOnce()
        {
            using var db = new TestDatabase();
            var osu = new FakeOsu();
            await using var server = new ServerFactory(db.ConnectionString, migrate: true) { SignIn = true, Osu = osu };
            using var client = browser(server);

            Assert.That((await client.GetAsync("/v1/auth/callback?code=abc&state=made-up")).StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));

            var start = await startAsync(client);
            await client.GetAsync($"/v1/auth/callback?code=abc&state={stateOf(start)}");
            Assert.That((await client.GetAsync($"/v1/auth/callback?code=abc&state={stateOf(start)}")).StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "a reload");
            Assert.That(osu.Exchanges, Is.EqualTo(1), "never sent to osu! twice");
        }

        [Test]
        public async Task TestCancelledInOsu()
        {
            using var db = new TestDatabase();
            await using var server = new ServerFactory(db.ConnectionString, migrate: true) { SignIn = true, Osu = new FakeOsu() };
            using var client = browser(server);

            var start = await startAsync(client);
            var back = await client.GetAsync($"/v1/auth/callback?error=access_denied&state={stateOf(start)}");
            Assert.That(QueryHelpers.ParseQuery(back.Headers.Location!.Query)["error"].ToString(), Is.EqualTo("cancelled"));
        }

        [TestCase("http")]
        [TestCase("timeout")]
        [TestCase("garbage")]
        public async Task TestOsuFailing(string how)
        {
            using var db = new TestDatabase();
            var osu = new FakeOsu
            {
                Failure = how switch
                {
                    "http" => new HttpRequestException("down"),
                    "timeout" => new TaskCanceledException("slow"),
                    _ => new System.Text.Json.JsonException("not json"),
                },
            };
            await using var server = new ServerFactory(db.ConnectionString, migrate: true) { SignIn = true, Osu = osu };
            using var client = browser(server);

            var start = await startAsync(client);
            var back = await client.GetAsync($"/v1/auth/callback?code=abc&state={stateOf(start)}");
            Assert.That(back.StatusCode, Is.EqualTo(HttpStatusCode.Redirect), "the client is told, rather than left waiting");
            Assert.That(QueryHelpers.ParseQuery(back.Headers.Location!.Query)["error"].ToString(), Is.EqualTo("osu-unreachable"));
        }

        [Test]
        public async Task TestBannedPlayersCantSignIn()
        {
            using var db = new TestDatabase();
            await using var server = new ServerFactory(db.ConnectionString, migrate: true) { SignIn = true, Osu = new FakeOsu() };
            using var client = browser(server);

            string token = await signInAsync(client);
            await scalar(db, "UPDATE users SET banned = true RETURNING 0");

            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
            Assert.That((await client.GetAsync("/v1/me")).StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized), "existing session stops working");
            client.DefaultRequestHeaders.Authorization = null;

            var start = await startAsync(client);
            var back = await client.GetAsync($"/v1/auth/callback?code=abc&state={stateOf(start)}");
            Assert.That(QueryHelpers.ParseQuery(back.Headers.Location!.Query)["error"].ToString(), Is.EqualTo("banned"));
        }

        [Test]
        public async Task TestSigningInAgainUpdatesThePlayer()
        {
            using var db = new TestDatabase();
            var osu = new FakeOsu();
            await using var server = new ServerFactory(db.ConnectionString, migrate: true) { SignIn = true, Osu = osu };
            using var client = browser(server);

            await signInAsync(client);
            osu.User = osu.User with { Username = "peppy2", GlobalRank = null };
            await signInAsync(client);

            Assert.That(await scalar(db, "SELECT count(*) FROM users"), Is.EqualTo(1), "same osu! account, same player");
            Assert.That(await scalar(db, "SELECT count(*) FROM users WHERE username = 'peppy2' AND global_rank IS NULL"), Is.EqualTo(1));
        }

        [Test]
        public async Task TestBadPortsAndRateLimit()
        {
            using var db = new TestDatabase();
            await using var server = new ServerFactory(db.ConnectionString, migrate: true) { SignIn = true, Osu = new FakeOsu() };
            using var client = browser(server);

            Assert.That((await client.PostAsJsonAsync("/v1/auth/start", new StartRequest(80, "tag"))).StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            for (int i = 0; i < 9; i++)
                Assert.That((await client.PostAsJsonAsync("/v1/auth/start", new StartRequest(port, "tag"))).StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That((await client.PostAsJsonAsync("/v1/auth/start", new StartRequest(port, "tag"))).StatusCode, Is.EqualTo(HttpStatusCode.TooManyRequests));
        }

        /// <summary>A client that, like a browser here, doesn't follow the redirect to the (absent) loopback listener.</summary>
        private static HttpClient browser(ServerFactory server) => server.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        private static async Task<StartResponse> startAsync(HttpClient client) =>
            (await (await client.PostAsJsonAsync("/v1/auth/start", new StartRequest(port, "tag"))).Content.ReadFromJsonAsync<StartResponse>())!;

        private static string stateOf(StartResponse start) => Uri.EscapeDataString(QueryHelpers.ParseQuery(new Uri(start.AuthorizeUrl).Query)["state"]!);

        private static async Task<string> signInAsync(HttpClient client)
        {
            var start = await startAsync(client);
            var back = await client.GetAsync($"/v1/auth/callback?code=abc&state={stateOf(start)}");
            string code = QueryHelpers.ParseQuery(back.Headers.Location!.Query)["code"]!;
            var done = await (await client.PostAsJsonAsync("/v1/auth/complete", new CompleteRequest(start.LoginId, code))).Content.ReadFromJsonAsync<CompleteResponse>();
            return done!.SessionToken;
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
