using System;
using System.IO;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using NUnit.Framework;
using Offbeat.Core.Drills;
using Offbeat.Server.Admin;

namespace Offbeat.Server.Tests
{
    [TestFixture]
    public sealed class AdminCliTest : IDisposable
    {
        private TestDatabase db = null!;
        private ServerFactory server = null!;
        private NpgsqlDataSource database = null!;

        [SetUp]
        public void SetUp()
        {
            db = new TestDatabase();
            server = new ServerFactory(db.ConnectionString, migrate: true);
            using (server.CreateClient())
            {
            }

            database = server.Services.GetRequiredService<NpgsqlDataSource>();
        }

        [TearDown]
        public void Dispose()
        {
            server?.Dispose();
            db?.Dispose();
        }

        private async Task<(int Code, string Output)> admin(params string[] args)
        {
            using var output = new StringWriter();
            int code = await AdminCli.RunAsync(args, database, output, "admin:test");
            return (code, output.ToString());
        }

        private async Task<long> scalar(string sql)
        {
            await using var command = database.CreateCommand(sql);
            return Convert.ToInt64(await command.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture);
        }

        private async Task<string> text(string sql)
        {
            await using var command = database.CreateCommand(sql);
            return (string)(await command.ExecuteScalarAsync())!;
        }

        /// <summary>A player with a session and a flagged run on the first ranked drill.</summary>
        private async Task<(long Player, long Run)> flaggedRunAsync()
        {
            long player = await scalar("INSERT INTO users (osu_id, username) VALUES (2, 'suspect') RETURNING id");
            await scalar($"INSERT INTO sessions (token_hash, user_id, expires_at) VALUES ('\\x01', {player}, now() + interval '1 day') RETURNING 0");
            long run = await scalar($"""
                INSERT INTO runs (user_id, drill_id, od, log, client_version, completed, accuracy, unstable_rate, taps_per_second, top_bpm,
                                  status, flags, log_sha256)
                VALUES ({player}, (SELECT min(id) FROM drills), 8, '\x00', 't', true, 1, 5, 0, 0, 'flagged', '{"{too-consistent}"}', '\x02')
                RETURNING id
                """);
            return (player, run);
        }

        [Test]
        public async Task TestReviewingAFlaggedRun()
        {
            var (_, run) = await flaggedRunAsync();

            var (code, listing) = await admin("flagged");
            Assert.That(code, Is.Zero);
            Assert.That(listing, Does.Contain($"run {run}").And.Contain("suspect").And.Contain("too-consistent"));

            var (_, detail) = await admin("run", run.ToString(System.Globalization.CultureInfo.InvariantCulture));
            Assert.That(detail, Does.Contain("flagged").And.Contain("UR 5.0"));

            Assert.That((await admin("approve", run.ToString(System.Globalization.CultureInfo.InvariantCulture), "checked the replay")).Code, Is.Zero);
            Assert.That(await text($"SELECT status FROM runs WHERE id = {run}"), Is.EqualTo("ok"));
            Assert.That((await admin("flagged")).Output, Does.Contain("Nothing waiting"));

            Assert.That((await admin("hide", run.ToString(System.Globalization.CultureInfo.InvariantCulture))).Code, Is.Zero);
            Assert.That(await text($"SELECT status FROM runs WHERE id = {run}"), Is.EqualTo("hidden"));

            var (_, log) = await admin("audit");
            Assert.That(log, Does.Contain("run-hidden").And.Contain("run-approved").And.Contain("checked the replay").And.Contain("admin:test"));
        }

        [Test]
        public async Task TestBanEndsSessions()
        {
            var (player, _) = await flaggedRunAsync();
            string id = player.ToString(System.Globalization.CultureInfo.InvariantCulture);

            Assert.That((await admin("ban", id, "bot")).Code, Is.Zero);
            Assert.That(await scalar($"SELECT count(*) FROM users WHERE id = {player} AND banned"), Is.EqualTo(1));
            Assert.That(await scalar($"SELECT count(*) FROM sessions WHERE user_id = {player}"), Is.Zero, "signed out at once");

            Assert.That((await admin("unban", id)).Code, Is.Zero);
            Assert.That(await scalar($"SELECT count(*) FROM users WHERE id = {player} AND banned"), Is.Zero);
            Assert.That((await admin("audit")).Output, Does.Contain("player-banned").And.Contain("player-unbanned"));
        }

        [Test]
        public async Task TestRankingAndRetiringDrills()
        {
            string file = Path.Combine(Path.GetTempPath(), $"offbeat-spec-{Guid.NewGuid():N}.json");
            await File.WriteAllTextAsync(file, DrillJson.Serialize(new StreamDrill { Bpm = 222, Notes = 64 }));

            try
            {
                var (code, said) = await admin("rank", file, "8", "Stream", "222");
                Assert.That(code, Is.Zero, said);
                long drill = await scalar("SELECT max(id) FROM drills WHERE title = 'Stream 222'");

                Assert.That((await admin("drills")).Output, Does.Contain($"drill {drill}  ranked"));

                Assert.That((await admin("unrank", drill.ToString(System.Globalization.CultureInfo.InvariantCulture), "too easy")).Code, Is.Zero);
                Assert.That((await admin("drills")).Output, Does.Contain($"drill {drill}  retired"));
                Assert.That((await admin("audit")).Output, Does.Contain("drill-ranked").And.Contain("drill-unranked"));
            }
            finally
            {
                File.Delete(file);
            }
        }

        [Test]
        public async Task TestMistakes()
        {
            Assert.That((await admin()).Code, Is.EqualTo(2));
            Assert.That((await admin("explode")).Code, Is.EqualTo(2));
            Assert.That((await admin("approve", "abc")).Code, Is.EqualTo(2));
            Assert.That((await admin("approve", "999999")).Code, Is.EqualTo(1));
            Assert.That((await admin("ban", "999999")).Code, Is.EqualTo(1));
            Assert.That((await admin("run", "999999")).Code, Is.EqualTo(1));
            Assert.That((await admin("run", "99999999999999999999999")).Code, Is.EqualTo(2), "too big a number");
            Assert.That((await admin("rank", "no-such-file.json", "8", "Missing")).Code, Is.EqualTo(1));

            long challenge = await scalar("SELECT drill_id FROM challenges WHERE starts_at <= now() AND now() < ends_at UNION ALL SELECT -1 LIMIT 1");
            if (challenge < 0)
            {
                using var client = server.CreateClient();
                await client.GetAsync("/v1/challenges/current");
                challenge = await scalar("SELECT drill_id FROM challenges LIMIT 1");
            }

            Assert.That((await admin("unrank", challenge.ToString(System.Globalization.CultureInfo.InvariantCulture))).Code, Is.EqualTo(1), "this week's challenge");

            string file = Path.Combine(Path.GetTempPath(), $"offbeat-spec-{Guid.NewGuid():N}.json");
            await File.WriteAllTextAsync(file, """{"kind":"stream"}""");
            try
            {
                Assert.That((await admin("rank", file, "8", "Broken")).Code, Is.EqualTo(2), "an invalid spec is refused");
            }
            finally
            {
                File.Delete(file);
            }
        }
    }
}
