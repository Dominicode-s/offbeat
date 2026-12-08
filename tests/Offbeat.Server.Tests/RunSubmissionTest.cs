using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Npgsql;
using NUnit.Framework;
using Offbeat.Core.Drills;
using Offbeat.Server.Auth;
using Offbeat.Server.Runs;

namespace Offbeat.Server.Tests
{
    [TestFixture]
    public class RunSubmissionTest
    {
        private const long ms = 1_000_000;

        [TestCase("1.2.3", "1.2.0", true)]
        [TestCase("1.2.3+abc", "1.2.3", true)]
        [TestCase("1.2.2", "1.2.3", false)]
        [TestCase("0.0.0", "", true)]
        [TestCase("junk", "1.0.0", false)]
        [TestCase(null, "1.0.0", false)]
        public void TestVersionGate(string? client, string minimum, bool allowed)
        {
            Assert.That(ClientVersion.IsAtLeast(client, minimum), Is.EqualTo(allowed));
        }

        [Test]
        public async Task TestRankedDrillsAreReadable()
        {
            using var db = new TestDatabase();
            await using var server = new ServerFactory(db.ConnectionString, migrate: true);
            using var client = server.CreateClient();

            var drills = await client.GetFromJsonAsync<List<RankedDrill>>("/v1/drills/ranked");
            Assert.That(drills, Has.Count.EqualTo(9), "the 8 standing ranked drills and this week's challenge");
            foreach (var drill in drills!)
                Assert.DoesNotThrow(() => DrillJson.Deserialize(drill.Spec.GetRawText()).Generate(), drill.Title);
        }

        [Test]
        public async Task TestSubmissionIsRescored()
        {
            using var db = new TestDatabase();
            await using var server = new ServerFactory(db.ConnectionString, migrate: true);
            using var client = await signedIn(server, db);
            var (id, spec) = await rankedStream(client);

            var response = await client.PostAsJsonAsync("/v1/runs", submission(id, played(spec, sdMs: 8)));
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Created));
            var result = await response.Content.ReadFromJsonAsync<RunResult>();

            Assert.That(result!.Status, Is.EqualTo("ok"));
            Assert.That(result.Flags, Is.Empty);
            Assert.That(result.Accuracy, Is.EqualTo(DrillSummary.Of(played(spec, sdMs: 8)).Accuracy), "worked out on the server, the same as on the client");

            var again = await client.PostAsJsonAsync("/v1/runs", submission(id, played(spec, sdMs: 8)));
            Assert.That(again.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "the same run twice");
            Assert.That((await again.Content.ReadFromJsonAsync<DuplicateRun>())!.RunId, Is.EqualTo(result.RunId));
        }

        [Test]
        public async Task TestImplausibleRunsAreFlaggedNotDropped()
        {
            using var db = new TestDatabase();
            await using var server = new ServerFactory(db.ConnectionString, migrate: true);
            using var client = await signedIn(server, db);
            var (id, spec) = await rankedStream(client);

            var result = await (await client.PostAsJsonAsync("/v1/runs", submission(id, played(spec, sdMs: 0.3)))).Content.ReadFromJsonAsync<RunResult>();
            Assert.That(result!.Status, Is.EqualTo("flagged"));
            Assert.That(result.Flags, Does.Contain("too-consistent"));
            Assert.That(await scalar(db, "SELECT count(*) FROM runs WHERE status = 'flagged'"), Is.EqualTo(1), "kept for review");
            Assert.That(await scalar(db, "SELECT count(*) FROM audit_log WHERE action = 'run-flagged'"), Is.EqualTo(1));
        }

        [Test]
        public async Task TestReplayedByAnotherPlayerIsFlagged()
        {
            using var db = new TestDatabase();
            await using var server = new ServerFactory(db.ConnectionString, migrate: true);
            using var first = await signedIn(server, db, osuId: 1);
            using var second = await signedIn(server, db, osuId: 2);
            var (id, spec) = await rankedStream(first);
            var run = played(spec, sdMs: 8);

            await first.PostAsJsonAsync("/v1/runs", submission(id, run));
            var copy = await (await second.PostAsJsonAsync("/v1/runs", submission(id, run))).Content.ReadFromJsonAsync<RunResult>();

            Assert.That(copy!.Flags, Does.Contain("replay"));
        }

        [Test]
        public async Task TestCopiesOfHandedOutLogsAreFlagged()
        {
            using var db = new TestDatabase();
            await using var server = new ServerFactory(db.ConnectionString, migrate: true);
            using var first = await signedIn(server, db, osuId: 1);
            using var second = await signedIn(server, db, osuId: 2);
            using var third = await signedIn(server, db, osuId: 3);
            var (id, spec) = await rankedStream(first);

            var original = played(spec, sdMs: 8);
            var posted = await (await first.PostAsJsonAsync("/v1/runs", submission(id, original))).Content.ReadFromJsonAsync<RunResult>();

            // Someone else's honest run, before and after the log's handed out: not a copy.
            var honest = await (await third.PostAsJsonAsync("/v1/runs", submission(id, played(spec, sdMs: 8, seed: 77)))).Content.ReadFromJsonAsync<RunResult>();
            Assert.That(honest!.Flags, Is.Empty);

            Assert.That((await second.GetAsync($"/v1/runs/{posted!.RunId}/log")).StatusCode, Is.EqualTo(HttpStatusCode.OK));

            // The log with every tap nudged by up to ±5 ms: a different log, so no replay flag, but it follows the original.
            var copy = await (await second.PostAsJsonAsync("/v1/runs", submission(id, played(spec, sdMs: 3, seed: 9, copying: original)))).Content.ReadFromJsonAsync<RunResult>();
            Assert.That(copy!.Flags, Does.Contain("copied"));
            Assert.That(copy.Flags, Does.Not.Contain("replay"));

            var honestAgain = await (await third.PostAsJsonAsync("/v1/runs", submission(id, played(spec, sdMs: 8, seed: 78)))).Content.ReadFromJsonAsync<RunResult>();
            Assert.That(honestAgain!.Flags, Is.Empty);
        }

        [Test]
        public async Task TestRefusals()
        {
            using var db = new TestDatabase();
            await using var server = new ServerFactory(db.ConnectionString, migrate: true) { MinimumClientVersion = "1.0.0" };
            using var client = await signedIn(server, db);
            var (id, spec) = await rankedStream(client);
            var good = submission(id, played(spec, sdMs: 8)) with { ClientVersion = "1.0.0" };

            Assert.That((await client.PostAsJsonAsync("/v1/runs", good with { ClientVersion = "0.9.0" })).StatusCode, Is.EqualTo(HttpStatusCode.UpgradeRequired));
            Assert.That((await client.PostAsJsonAsync("/v1/runs", good with { OverallDifficulty = 5 })).StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That((await client.PostAsJsonAsync("/v1/runs", good with { DrillId = 999 })).StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That((await client.PostAsJsonAsync("/v1/runs", good with { Log = "not base64!" })).StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That((await client.PostAsJsonAsync("/v1/runs", good with { Log = Convert.ToBase64String(new byte[] { 1, 2, 3 }) })).StatusCode,
                Is.EqualTo(HttpStatusCode.BadRequest), "not a log");

            var empty = new DrillRun(spec, 8, new[] { new DrillSetRun(0, spec.Generate(), DrillJudge.Replay(spec.Generate(), new HitWindows(8), Array.Empty<DrillTap>())) }, true);
            Assert.That((await client.PostAsJsonAsync("/v1/runs", submission(id, empty) with { ClientVersion = "1.0.0" })).StatusCode, Is.EqualTo(HttpStatusCode.BadRequest),
                "nothing played");

            client.DefaultRequestHeaders.Authorization = null;
            Assert.That((await client.PostAsJsonAsync("/v1/runs", good)).StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(await scalar(db, "SELECT count(*) FROM runs"), Is.Zero);
        }

        [Test]
        public async Task TestRankedLadderMustFollowItsRules()
        {
            using var db = new TestDatabase();
            await using var server = new ServerFactory(db.ConnectionString, migrate: true);
            using var client = await signedIn(server, db);
            var drills = await client.GetFromJsonAsync<List<RankedDrill>>("/v1/drills/ranked");
            var ladder = drills!.Single(d => d.Spec.GetProperty("kind").GetString() == "bpm-ladder");
            var spec = (BpmLadderDrill)DrillJson.Deserialize(ladder.Spec.GetRawText());

            // A forged log: an empty first set, then a perfect second one.
            var set1 = spec.GenerateSet(1);
            var forged = new DrillRun(spec, 8, new[]
            {
                new DrillSetRun(0, spec.GenerateSet(0), DrillJudge.Replay(spec.GenerateSet(0), new HitWindows(8), Array.Empty<DrillTap>())),
                new DrillSetRun(1, set1, DrillJudge.Replay(set1, new HitWindows(8), set1.Notes.Select(n => new DrillTap(n.TimeNanos, TapKey.Primary)))),
            }, true);

            Assert.That((await client.PostAsJsonAsync("/v1/runs", submission(ladder.Id, forged))).StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        }

        private static RunSubmission submission(long drillId, DrillRun run) =>
            new RunSubmission(drillId, run.OverallDifficulty, run.Completed, "0.0.0", Convert.ToBase64String(DrillLog.Write(run)));

        /// <summary>A human-ish run: errors spread with SD <paramref name="sdMs"/>, at 100 ns resolution.</summary>
        private static DrillRun played(DrillSpec spec, double sdMs, ulong seed = 5, DrillRun? copying = null)
        {
            var chart = spec.Generate();
            var random = new DrillRandom(seed);
            long last = long.MinValue;
            var taps = chart.Notes.Select(n =>
            {
                double z = Enumerable.Range(0, 12).Sum(_ => random.NextInt(1_000_000) / 1e6) - 6;
                long basis = copying?.Sets[0].Judge.Taps[n.Index].TimeNanos ?? n.TimeNanos;
                last = Math.Max(last, basis + (long)(z * sdMs * ms) / 100 * 100);
                return new DrillTap(last, (TapKey)(n.Index % 2));
            }).ToArray();
            return new DrillRun(spec, 8, new[] { new DrillSetRun(0, chart, DrillJudge.Replay(chart, new HitWindows(8), taps)) }, true);
        }

        private static async Task<(long Id, DrillSpec Spec)> rankedStream(HttpClient client)
        {
            var drills = await client.GetFromJsonAsync<List<RankedDrill>>("/v1/drills/ranked");
            var stream = drills!.First(d => d.Spec.GetProperty("kind").GetString() == "stream");
            return (stream.Id, DrillJson.Deserialize(stream.Spec.GetRawText()));
        }

        /// <summary>A client signed in as a new player (made directly in the database).</summary>
        private static async Task<HttpClient> signedIn(ServerFactory server, TestDatabase db, long osuId = 1)
        {
            // Start the server first: it migrates as it starts, and the player goes in its tables.
            var client = server.CreateClient();
            string token = Guid.NewGuid().ToString("N");
            await using (var connection = new NpgsqlConnection(db.ConnectionString))
            {
                await connection.OpenAsync();
                await using var command = new NpgsqlCommand("""
                    WITH u AS (INSERT INTO users (osu_id, username) VALUES ($1, $2) RETURNING id)
                    INSERT INTO sessions (token_hash, user_id, expires_at) SELECT $3, id, now() + interval '1 day' FROM u
                    """, connection);
                command.Parameters.Add(new NpgsqlParameter { Value = osuId });
                command.Parameters.Add(new NpgsqlParameter { Value = $"player{osuId}" });
                command.Parameters.Add(new NpgsqlParameter { Value = Secrets.Hash(token) });
                await command.ExecuteNonQueryAsync();
            }

            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
            return client;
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
