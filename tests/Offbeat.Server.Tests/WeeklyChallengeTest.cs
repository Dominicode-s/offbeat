using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using NUnit.Framework;
using Offbeat.Core.Drills;
using Offbeat.Server.Auth;
using Offbeat.Server.Challenges;
using Offbeat.Server.Runs;

namespace Offbeat.Server.Tests
{
    [TestFixture]
    public class WeeklyChallengeTest
    {
        [TestCase("2026-12-07T00:00:00Z", "2026-12-07T00:00:00Z")] // a Monday, exactly
        [TestCase("2026-12-13T23:59:59Z", "2026-12-07T00:00:00Z")] // that Sunday night
        [TestCase("2026-12-14T00:00:00Z", "2026-12-14T00:00:00Z")]
        [TestCase("2026-12-09T12:00:00+09:00", "2026-12-07T00:00:00Z")] // times are UTC
        public void TestWeeksStartOnMondayUtc(string now, string start)
        {
            Assert.That(Weekly.WeekOf(DateTimeOffset.Parse(now, System.Globalization.CultureInfo.InvariantCulture)).Start,
                Is.EqualTo(DateTimeOffset.Parse(start, System.Globalization.CultureInfo.InvariantCulture)));
        }

        [Test]
        public void TestEachWeekIsNewButTheSameForEveryone()
        {
            var weeks = Enumerable.Range(0, 12).Select(w => Weekly.DrillFor(w)).ToArray();

            Assert.That(Weekly.DrillFor(5), Is.EqualTo(weeks[5]), "deterministic");
            Assert.That(weeks.Select(w => w.Seed).Distinct().Count(), Is.EqualTo(12), "a new seed each week");
            Assert.That(weeks.Select(w => w.GetType()).Distinct().Count(), Is.GreaterThan(1), "rotates");
            foreach (var week in weeks)
                Assert.DoesNotThrow(() => week.Generate(), week.Describe());
            Assert.That(weeks[4].Generate().Notes, Is.Not.EqualTo((weeks[4] with { Seed = weeks[4].Seed + 1 }).Generate().Notes),
                "the seed changes the notes");
        }

        [Test]
        public async Task TestMadeOnceAndListedWithTheRankedDrills()
        {
            using var db = new TestDatabase();
            await using var server = new ServerFactory(db.ConnectionString, migrate: true);
            using var client = server.CreateClient();
            var database = server.Services.GetRequiredService<NpgsqlDataSource>();

            var all = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => Weekly.EnsureCurrentAsync(database, DateTimeOffset.UtcNow, default)));
            Assert.That(all.Select(c => c.Drill.Id).Distinct().Count(), Is.EqualTo(1), "one challenge, however many ask at once");

            var current = await client.GetFromJsonAsync<Challenge>("/v1/challenges/current");
            Assert.That(current!.Drill.Id, Is.EqualTo(all[0].Drill.Id));
            Assert.That(current.EndsAt - current.StartsAt, Is.EqualTo(TimeSpan.FromDays(7)));
            Assert.That(current.Drill.Title, Does.StartWith("Weekly challenge"));

            var ranked = await client.GetFromJsonAsync<List<RankedDrill>>("/v1/drills/ranked");
            Assert.That(ranked!.Select(d => d.Id), Does.Contain(current.Drill.Id));
        }

        [Test]
        public async Task TestPastChallengesStopTakingRuns()
        {
            using var db = new TestDatabase();
            await using var server = new ServerFactory(db.ConnectionString, migrate: true);
            using var client = server.CreateClient();
            var database = server.Services.GetRequiredService<NpgsqlDataSource>();

            var lastWeek = await Weekly.EnsureCurrentAsync(database, DateTimeOffset.UtcNow.AddDays(-7), default);
            var thisWeek = await Weekly.EnsureCurrentAsync(database, DateTimeOffset.UtcNow, default);
            Assert.That(lastWeek.Drill.Id, Is.Not.EqualTo(thisWeek.Drill.Id));

            var ranked = await client.GetFromJsonAsync<List<RankedDrill>>("/v1/drills/ranked");
            Assert.That(ranked!.Select(d => d.Id), Does.Not.Contain(lastWeek.Drill.Id));

            // A run for last week's: refused as no longer ranked.
            string token = Guid.NewGuid().ToString("N");
            await using (var connection = new NpgsqlConnection(db.ConnectionString))
            {
                await connection.OpenAsync();
                await using var command = new NpgsqlCommand("""
                    WITH u AS (INSERT INTO users (osu_id, username) VALUES (1, 'p') RETURNING id)
                    INSERT INTO sessions (token_hash, user_id, expires_at) SELECT $1, id, now() + interval '1 day' FROM u
                    """, connection);
                command.Parameters.Add(new NpgsqlParameter { Value = Secrets.Hash(token) });
                await command.ExecuteNonQueryAsync();
            }

            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
            var spec = DrillJson.Deserialize(lastWeek.Drill.Spec.GetRawText());
            var chart = spec.Generate();
            var run = new DrillRun(spec, 8, new[] { new DrillSetRun(0, chart, DrillJudge.Replay(chart, new HitWindows(8), chart.Notes.Select(n => new DrillTap(n.TimeNanos, TapKey.Primary)))) }, true);
            var response = await client.PostAsJsonAsync("/v1/runs", new RunSubmission(lastWeek.Drill.Id, 8, true, "0.0.0", Convert.ToBase64String(DrillLog.Write(run))));
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));

            // This week's takes them.
            var current = DrillJson.Deserialize(thisWeek.Drill.Spec.GetRawText());
            var currentChart = current.Generate();
            var good = new DrillRun(current, 8, new[]
            {
                new DrillSetRun(0, currentChart, DrillJudge.Replay(currentChart, new HitWindows(8), currentChart.Notes.Select((n, i) => new DrillTap(n.TimeNanos + (i % 7 - 3) * 1_700_000 + i * 137, TapKey.Primary)))),
            }, true);
            var accepted = await client.PostAsJsonAsync("/v1/runs", new RunSubmission(thisWeek.Drill.Id, 8, true, "0.0.0", Convert.ToBase64String(DrillLog.Write(good))));
            Assert.That(accepted.StatusCode, Is.EqualTo(HttpStatusCode.Created));

            // Its board is still there to look at.
            Assert.That((await client.GetAsync($"/v1/leaderboards/{lastWeek.Drill.Id}")).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        }
    }
}
