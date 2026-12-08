using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using Npgsql;
using NUnit.Framework;
using Offbeat.Server.Auth;
using Offbeat.Server.Boards;

namespace Offbeat.Server.Tests
{
    [TestFixture]
    public class LeaderboardTest
    {
        [TestCase("""{"kind":"speed-test"}""", "taps_per_second DESC")]
        [TestCase("""{"kind":"bpm-ladder"}""", "top_bpm DESC, top_set_ur ASC")]
        [TestCase("""{"kind":"alternate-check","strict":false}""", "keyed_accuracy DESC, unstable_rate ASC")]
        [TestCase("""{"kind":"alternate-check","strict":true}""", "accuracy DESC, unstable_rate ASC")]
        [TestCase("""{"kind":"stream"}""", "accuracy DESC, unstable_rate ASC")]
        public void TestRankingPerDrillType(string spec, string keys)
        {
            Assert.That(BoardEndpoints.OrderFor(JsonDocument.Parse(spec).RootElement), Is.EqualTo(keys + ", submitted_at ASC, id ASC"));
        }

        [TestCase(1, 1)]
        [TestCase(9, 1)]
        [TestCase(10, 2)]
        [TestCase(9_999, 4)]
        [TestCase(123_456, 6)]
        public void TestBrackets(int rank, int digits) => Assert.That(BoardEndpoints.BracketOf(rank), Is.EqualTo(digits));

        /// <summary>A board's worth of players and runs, made directly in the database.</summary>
        private sealed class World : IAsyncDisposable
        {
            private readonly TestDatabase db = new TestDatabase();
            public ServerFactory Server { get; }
            public long StreamDrill { get; private set; }
            public long SpeedDrill { get; private set; }

            private World()
            {
                Server = new ServerFactory(db.ConnectionString, migrate: true);
            }

            public static async Task<World> CreateAsync()
            {
                var world = new World();
                using (world.Server.CreateClient()) // starts it: migrates
                {
                }

                world.StreamDrill = await world.scalarAsync("SELECT id FROM drills WHERE spec->>'kind' = 'stream'");
                world.SpeedDrill = await world.scalarAsync("SELECT id FROM drills WHERE spec->>'kind' = 'speed-test'");
                return world;
            }

            public async Task<long> PlayerAsync(string name, string? country = "GB", int? rank = 5000, bool banned = false)
            {
                await using var connection = new NpgsqlConnection(db.ConnectionString);
                await connection.OpenAsync();
                await using var command = new NpgsqlCommand(
                    "INSERT INTO users (osu_id, username, country, global_rank, banned) VALUES ((random() * 1e9)::bigint, $1, $2, $3, $4) RETURNING id", connection);
                command.Parameters.Add(new NpgsqlParameter { Value = name });
                command.Parameters.Add(new NpgsqlParameter { Value = (object?)country ?? DBNull.Value });
                command.Parameters.Add(new NpgsqlParameter { Value = (object?)rank ?? DBNull.Value });
                command.Parameters.Add(new NpgsqlParameter { Value = banned });
                return (long)(await command.ExecuteScalarAsync())!;
            }

            public async Task<long> RunAsync(long player, long drill, double accuracy = 1, double ur = 100, double tps = 0, string status = "ok", bool completed = true,
                                             int minutesAgo = 0)
            {
                await using var connection = new NpgsqlConnection(db.ConnectionString);
                await connection.OpenAsync();
                await using var command = new NpgsqlCommand("""
                    INSERT INTO runs (user_id, drill_id, od, log, client_version, completed, accuracy, unstable_rate, taps_per_second, top_bpm,
                                      status, log_sha256, submitted_at)
                    VALUES ($1, $2, 8, '\x00', 't', $3, $4, $5, $6, 0, $7, gen_random_uuid()::text::bytea, now() - make_interval(mins => $8))
                    RETURNING id
                    """, connection);
                foreach (object value in new object[] { player, drill, completed, accuracy, ur, tps, status, minutesAgo })
                    command.Parameters.Add(new NpgsqlParameter { Value = value });
                return (long)(await command.ExecuteScalarAsync())!;
            }

            public async Task<HttpClient> SignedInAsAsync(long player)
            {
                string token = Guid.NewGuid().ToString("N");
                await using (var connection = new NpgsqlConnection(db.ConnectionString))
                {
                    await connection.OpenAsync();
                    await using var command = new NpgsqlCommand("INSERT INTO sessions (token_hash, user_id, expires_at) VALUES ($1, $2, now() + interval '1 day')", connection);
                    command.Parameters.Add(new NpgsqlParameter { Value = Secrets.Hash(token) });
                    command.Parameters.Add(new NpgsqlParameter { Value = player });
                    await command.ExecuteNonQueryAsync();
                }

                var client = Server.CreateClient();
                client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
                return client;
            }

            public Task<long> ScalarAsync(string sql) => scalarAsync(sql);

            private async Task<long> scalarAsync(string sql)
            {
                await using var connection = new NpgsqlConnection(db.ConnectionString);
                await connection.OpenAsync();
                await using var command = new NpgsqlCommand(sql, connection);
                return Convert.ToInt64(await command.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture);
            }

            public async ValueTask DisposeAsync()
            {
                await Server.DisposeAsync();
                db.Dispose();
            }
        }

        private static async Task<Board> get(HttpClient client, string url) => (await client.GetFromJsonAsync<Board>(url))!;

        [Test]
        public async Task TestRunLogsForGhosts()
        {
            await using var world = await World.CreateAsync();
            long a = await world.PlayerAsync("a"), banned = await world.PlayerAsync("banned", banned: true);
            long shown = await world.RunAsync(a, world.StreamDrill, accuracy: 0.97);
            long worse = await world.RunAsync(a, world.StreamDrill, accuracy: 0.90);
            long flagged = await world.RunAsync(a, world.StreamDrill, status: "flagged");
            long stopped = await world.RunAsync(a, world.StreamDrill, completed: false);
            long theirs = await world.RunAsync(banned, world.StreamDrill);

            using var client = world.Server.CreateClient();
            var log = await client.GetFromJsonAsync<Offbeat.Server.Runs.RunLog>($"/v1/runs/{shown}/log");
            Assert.That(log, Is.EqualTo(new Offbeat.Server.Runs.RunLog(shown, world.StreamDrill, "a", 8, true, "AA==")));

            Assert.That(await world.ScalarAsync($"SELECT log_served::int FROM runs WHERE id = {shown}"), Is.EqualTo(1), "marked as handed out");

            foreach (long hidden in new[] { worse, flagged, stopped, theirs, 999_999 })
                Assert.That((await client.GetAsync($"/v1/runs/{hidden}/log")).StatusCode, Is.EqualTo(HttpStatusCode.NotFound), $"run {hidden}");
        }

        [Test]
        public async Task TestBestRunPerPlayerInOrder()
        {
            await using var world = await World.CreateAsync();
            long a = await world.PlayerAsync("a"), b = await world.PlayerAsync("b"), c = await world.PlayerAsync("c");

            await world.RunAsync(a, world.StreamDrill, accuracy: 0.95);
            await world.RunAsync(a, world.StreamDrill, accuracy: 0.99, ur: 90); // a's best
            await world.RunAsync(b, world.StreamDrill, accuracy: 0.99, ur: 80); // same accuracy, tighter: above a
            await world.RunAsync(c, world.StreamDrill, accuracy: 1.0, status: "flagged"); // not shown
            await world.RunAsync(c, world.StreamDrill, accuracy: 1.0, completed: false); // not shown
            await world.RunAsync(c, world.StreamDrill, accuracy: 0.90);

            using var client = world.Server.CreateClient();
            var board = await get(client, $"/v1/leaderboards/{world.StreamDrill}");

            Assert.That(board.Entries.Select(e => e.Player.Username), Is.EqualTo(new[] { "b", "a", "c" }));
            Assert.That(board.Entries.Select(e => e.Rank), Is.EqualTo(new[] { 1L, 2, 3 }));
            Assert.That(board.Entries[1].Accuracy, Is.EqualTo(0.99), "a's best run");
            Assert.That(board.Total, Is.EqualTo(3));
            Assert.That(board.Me, Is.Null, "not signed in");
        }

        [Test]
        public async Task TestTiesGoToTheEarlierRunAndSpeedRanksByRate()
        {
            await using var world = await World.CreateAsync();
            long early = await world.PlayerAsync("early"), late = await world.PlayerAsync("late");
            await world.RunAsync(late, world.SpeedDrill, tps: 12, minutesAgo: 1);
            await world.RunAsync(early, world.SpeedDrill, tps: 12, minutesAgo: 60);

            using var client = world.Server.CreateClient();
            var board = await get(client, $"/v1/leaderboards/{world.SpeedDrill}");
            Assert.That(board.Entries.Select(e => e.Player.Username), Is.EqualTo(new[] { "early", "late" }));
        }

        [Test]
        public async Task TestBannedPlayersAreHidden()
        {
            await using var world = await World.CreateAsync();
            await world.RunAsync(await world.PlayerAsync("cheat", banned: true), world.StreamDrill);
            await world.RunAsync(await world.PlayerAsync("honest"), world.StreamDrill, accuracy: 0.5);

            using var client = world.Server.CreateClient();
            Assert.That((await get(client, $"/v1/leaderboards/{world.StreamDrill}")).Entries.Select(e => e.Player.Username), Is.EqualTo(new[] { "honest" }));
        }

        [Test]
        public async Task TestOwnRankIsPinned()
        {
            await using var world = await World.CreateAsync();
            for (int i = 0; i < 55; i++)
                await world.RunAsync(await world.PlayerAsync($"p{i}"), world.StreamDrill, accuracy: 1 - i / 1000.0);
            long me = await world.PlayerAsync("me");
            await world.RunAsync(me, world.StreamDrill, accuracy: 0.5);

            using var client = await world.SignedInAsAsync(me);
            var first = await get(client, $"/v1/leaderboards/{world.StreamDrill}");
            Assert.That(first.Entries, Has.Count.EqualTo(BoardEndpoints.PAGE_SIZE));
            Assert.That(first.Me!.Rank, Is.EqualTo(56), "off the page, but there");
            Assert.That(first.Entries.Any(e => e.Player.Id == me), Is.False);

            var second = await get(client, $"/v1/leaderboards/{world.StreamDrill}?page=2");
            Assert.That(second.Entries.Select(e => e.Rank), Is.EqualTo(Enumerable.Range(51, 6).Select(i => (long)i)));
            Assert.That(second.Entries[^1].Player.Id, Is.EqualTo(me));

            using var anonymous = world.Server.CreateClient();
            var past = await get(anonymous, $"/v1/leaderboards/{world.StreamDrill}?page=3");
            Assert.That(past.Entries, Is.Empty);
            Assert.That(past.Total, Is.EqualTo(56), "past the end, the total is still right");
            Assert.That(past.PageSize, Is.EqualTo(BoardEndpoints.PAGE_SIZE));
        }

        [Test]
        public async Task TestCountryAndBracket()
        {
            await using var world = await World.CreateAsync();
            long me = await world.PlayerAsync("me", country: "AU", rank: 4321);
            await world.RunAsync(me, world.StreamDrill);
            await world.RunAsync(await world.PlayerAsync("au5", country: "AU", rank: 12_345), world.StreamDrill);
            await world.RunAsync(await world.PlayerAsync("gb4", country: "GB", rank: 1234), world.StreamDrill);
            await world.RunAsync(await world.PlayerAsync("unranked", country: "GB", rank: null), world.StreamDrill);

            using var client = await world.SignedInAsAsync(me);
            var country = await get(client, $"/v1/leaderboards/{world.StreamDrill}?scope=country");
            Assert.That(country.Filter, Is.EqualTo("AU"));
            Assert.That(country.Entries.Select(e => e.Player.Username), Is.EquivalentTo(new[] { "me", "au5" }));

            var bracket = await get(client, $"/v1/leaderboards/{world.StreamDrill}?scope=bracket");
            Assert.That(bracket.Filter, Is.EqualTo("4"));
            Assert.That(bracket.Entries.Select(e => e.Player.Username), Is.EquivalentTo(new[] { "me", "gb4" }));

            using var anonymous = world.Server.CreateClient();
            Assert.That((await get(anonymous, $"/v1/leaderboards/{world.StreamDrill}?scope=country&country=gb")).Entries.Select(e => e.Player.Username),
                Is.EquivalentTo(new[] { "gb4", "unranked" }));
            Assert.That((await anonymous.GetAsync($"/v1/leaderboards/{world.StreamDrill}?scope=country")).StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That((await anonymous.GetAsync($"/v1/leaderboards/{world.StreamDrill}?scope=sideways")).StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That((await anonymous.GetAsync("/v1/leaderboards/999")).StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        }

        [Test]
        public async Task TestFriends()
        {
            await using var world = await World.CreateAsync();
            long me = await world.PlayerAsync("me"), friend = await world.PlayerAsync("friend"), stranger = await world.PlayerAsync("stranger");
            foreach (long p in new[] { me, friend, stranger })
                await world.RunAsync(p, world.StreamDrill);

            using var client = await world.SignedInAsAsync(me);
            Assert.That((await client.PutAsync($"/v1/friends/{friend}", null)).StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
            Assert.That((await client.PutAsync($"/v1/friends/{friend}", null)).StatusCode, Is.EqualTo(HttpStatusCode.NoContent), "twice is fine");
            Assert.That((await client.PutAsync($"/v1/friends/{me}", null)).StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That((await client.PutAsync("/v1/friends/999999", null)).StatusCode, Is.EqualTo(HttpStatusCode.NotFound));

            Assert.That((await client.GetFromJsonAsync<List<PlayerInfo>>("/v1/friends"))!.Select(p => p.Username), Is.EqualTo(new[] { "friend" }));
            var board = await get(client, $"/v1/leaderboards/{world.StreamDrill}?scope=friends");
            Assert.That(board.Entries.Select(e => e.Player.Username), Is.EquivalentTo(new[] { "me", "friend" }));

            await client.DeleteAsync($"/v1/friends/{friend}");
            Assert.That((await get(client, $"/v1/leaderboards/{world.StreamDrill}?scope=friends")).Entries.Select(e => e.Player.Username), Is.EqualTo(new[] { "me" }));

            using var anonymous = world.Server.CreateClient();
            Assert.That((await anonymous.GetAsync($"/v1/leaderboards/{world.StreamDrill}?scope=friends")).StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        }
    }
}
