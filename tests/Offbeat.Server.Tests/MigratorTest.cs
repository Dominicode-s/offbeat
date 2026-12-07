using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using NUnit.Framework;

namespace Offbeat.Server.Tests
{
    [TestFixture]
    public class MigratorTest
    {
        [Test]
        public void TestMigrationsAreNumberedInOrder()
        {
            var all = Migrator.All();

            Assert.That(all, Is.Not.Empty);
            Assert.That(all.Select(m => m.Version), Is.EqualTo(Enumerable.Range(1, all.Count)));
            Assert.That(all[0].Name, Is.EqualTo("initial"));
            Assert.That(all.All(m => m.Sql.Contains("CREATE", StringComparison.Ordinal) || m.Sql.Contains("ALTER", StringComparison.Ordinal)));
        }

        [Test]
        public async Task TestMigratesOnceAndOnlyOnce()
        {
            using var db = new TestDatabase();
            await using var server = new ServerFactory(db.ConnectionString);
            var migrator = server.Services.GetRequiredService<Migrator>();

            Assert.That(await migrator.MigrateAsync(), Is.EqualTo(Enumerable.Range(1, Migrator.All().Count)));
            Assert.That(await migrator.MigrateAsync(), Is.Empty, "nothing left to do");
            Assert.That(await scalar(db, "SELECT count(*) FROM schema_migrations"), Is.EqualTo(Migrator.All().Count));
            Assert.That(await scalar(db, "SELECT count(*) FROM users"), Is.Zero, "tables exist");
        }

        [Test]
        public async Task TestServerMigratesAsItStarts()
        {
            using var db = new TestDatabase();
            await using var server = new ServerFactory(db.ConnectionString, migrate: true);
            using var client = server.CreateClient(); // starts it

            Assert.That(await scalar(db, "SELECT count(*) FROM schema_migrations"), Is.EqualTo(Migrator.All().Count));
        }

        [Test]
        public async Task TestServersStartingTogetherMigrateOnce()
        {
            using var db = new TestDatabase();
            await using var a = new ServerFactory(db.ConnectionString);
            await using var b = new ServerFactory(db.ConnectionString);

            var results = await Task.WhenAll(
                a.Services.GetRequiredService<Migrator>().MigrateAsync(),
                b.Services.GetRequiredService<Migrator>().MigrateAsync());

            Assert.That(results.Sum(r => r.Count), Is.EqualTo(Migrator.All().Count), "between them, each migration once");
            Assert.That(await scalar(db, "SELECT count(*) FROM schema_migrations"), Is.EqualTo(Migrator.All().Count));
        }

        [Test]
        public async Task TestRefusesANewerDatabase()
        {
            using var db = new TestDatabase();
            await using var server = new ServerFactory(db.ConnectionString);
            var migrator = server.Services.GetRequiredService<Migrator>();
            await migrator.MigrateAsync();
            await scalar(db, "INSERT INTO schema_migrations (version, name) VALUES (999, 'future') RETURNING 0");

            var e = Assert.ThrowsAsync<InvalidOperationException>(() => migrator.MigrateAsync());
            Assert.That(e!.Message, Does.Contain("newer than this server"));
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
