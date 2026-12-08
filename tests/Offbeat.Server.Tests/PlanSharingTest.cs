using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using Npgsql;
using NUnit.Framework;
using Offbeat.Core.Drills;
using Offbeat.Core.Training;
using Offbeat.Server.Admin;
using Offbeat.Server.Auth;
using Offbeat.Server.Plans;

namespace Offbeat.Server.Tests
{
    [TestFixture]
    public sealed class PlanSharingTest : IDisposable
    {
        private TestDatabase db = null!;
        private ServerFactory server = null!;

        [SetUp]
        public void SetUp()
        {
            db = new TestDatabase();
            server = new ServerFactory(db.ConnectionString, migrate: true);
            using (server.CreateClient()) // starts it: migrates
            {
            }
        }

        [TearDown]
        public void Dispose()
        {
            server?.Dispose();
            db?.Dispose();
        }

        private static TrainingPlan plan(string name = "Mine") => new TrainingPlan(name, "Shared.", new[]
        {
            new PlanSession("Day 1", new[] { new PlanItem(new StreamDrill { Bpm = 190, Seed = 77 }, 2, new PlanTarget(130, null)) }),
        });

        private static JsonContent body(string planJson) => JsonContent.Create(new { plan = JsonDocument.Parse(planJson).RootElement });

        [Test]
        public async Task TestPublishAndFetch()
        {
            using var client = await signedInAsync("sharer");
            var response = await client.PostAsync("/v1/plans", body(PlanJson.Serialize(plan())));
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), await response.Content.ReadAsStringAsync());
            string code = (await response.Content.ReadFromJsonAsync<PublishedPlan>())!.Code;
            Assert.That(PlanShare.IsPublishedCode(code, out _), Is.True);

            using var anyone = server.CreateClient();
            var shared = (await anyone.GetFromJsonAsync<SharedPlan>($"/v1/plans/{code.ToLowerInvariant()[..4]}-{code.ToLowerInvariant()[4..]}"))!;
            Assert.That(shared.Code, Is.EqualTo(code));
            Assert.That(shared.Author, Is.EqualTo("sharer"));
            Assert.That(PlanJson.Deserialize(shared.Plan.GetRawText()), Is.EqualTo(PlanShare.WithoutSeeds(plan())), "stored as Offbeat writes it, without seeds");
        }

        [Test]
        public async Task TestPublishingNeedsSignInAndAValidPlan()
        {
            using var anonymous = server.CreateClient();
            Assert.That((await anonymous.PostAsync("/v1/plans", body(PlanJson.Serialize(plan())))).StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));

            using var client = await signedInAsync("sharer");
            Assert.That((await client.PostAsync("/v1/plans", body("""{"version":1,"name":"","description":"","sessions":[]}"""))).StatusCode,
                Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That((await client.PostAsync("/v1/plans", body("""{"name":"x"}"""))).StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));

            var missing = await client.PostAsync("/v1/plans", JsonContent.Create(new { other = 1 }));
            Assert.That(missing.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(await missing.Content.ReadAsStringAsync(), Does.Contain("No plan."));
        }

        [Test]
        public async Task TestUnknownAndMalformedCodes()
        {
            using var client = server.CreateClient();
            Assert.That((await client.GetAsync("/v1/plans/ABCD2345")).StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That((await client.GetAsync("/v1/plans/hello")).StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        }

        [Test]
        public async Task TestDailyLimit()
        {
            using var client = await signedInAsync("busy");
            for (int i = 0; i < PlanEndpoints.PER_PLAYER_PER_DAY; i++)
                Assert.That((await client.PostAsync("/v1/plans", body(PlanJson.Serialize(plan($"Plan {i}"))))).StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That((await client.PostAsync("/v1/plans", body(PlanJson.Serialize(plan("One more"))))).StatusCode, Is.EqualTo(HttpStatusCode.TooManyRequests));
        }

        [Test]
        public async Task TestHiddenPlansAndBannedAuthorsArentServed()
        {
            using var client = await signedInAsync("sharer");
            string first = (await (await client.PostAsync("/v1/plans", body(PlanJson.Serialize(plan())))).Content.ReadFromJsonAsync<PublishedPlan>())!.Code;
            string second = (await (await client.PostAsync("/v1/plans", body(PlanJson.Serialize(plan("Other"))))).Content.ReadFromJsonAsync<PublishedPlan>())!.Code;

            var output = new StringWriter();
            await using (var source = NpgsqlDataSource.Create(db.ConnectionString))
                Assert.That(await AdminCli.RunAsync(new[] { "hide-plan", first, "spam" }, source, output, "tester"), Is.Zero, output.ToString());

            using var anyone = server.CreateClient();
            Assert.That((await anyone.GetAsync($"/v1/plans/{first}")).StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That((await anyone.GetAsync($"/v1/plans/{second}")).StatusCode, Is.EqualTo(HttpStatusCode.OK));

            await execAsync("UPDATE users SET banned = true WHERE username = 'sharer'");
            Assert.That((await anyone.GetAsync($"/v1/plans/{second}")).StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        }

        private async Task<HttpClient> signedInAsync(string name)
        {
            string token = Guid.NewGuid().ToString("N");
            await using var connection = new NpgsqlConnection(db.ConnectionString);
            await connection.OpenAsync();

            long id;
            await using (var user = new NpgsqlCommand("INSERT INTO users (osu_id, username, country) VALUES ((random() * 1e9)::bigint, $1, 'GB') RETURNING id", connection))
            {
                user.Parameters.Add(new NpgsqlParameter { Value = name });
                id = (long)(await user.ExecuteScalarAsync())!;
            }

            await using (var session = new NpgsqlCommand("INSERT INTO sessions (token_hash, user_id, expires_at) VALUES ($1, $2, now() + interval '1 day')", connection))
            {
                session.Parameters.Add(new NpgsqlParameter { Value = Secrets.Hash(token) });
                session.Parameters.Add(new NpgsqlParameter { Value = id });
                await session.ExecuteNonQueryAsync();
            }

            var client = server.CreateClient();
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
            return client;
        }

        private async Task execAsync(string sql)
        {
            await using var connection = new NpgsqlConnection(db.ConnectionString);
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync();
        }
    }
}
