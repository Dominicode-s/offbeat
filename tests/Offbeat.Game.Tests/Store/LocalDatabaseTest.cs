using System;
using System.IO;
using Microsoft.Data.Sqlite;
using NUnit.Framework;
using Offbeat.Game.Store;

namespace Offbeat.Game.Tests.Store
{
    [TestFixture]
    public class LocalDatabaseTest
    {
        private string directory = null!;
        private string path = null!;

        [SetUp]
        public void SetUp()
        {
            directory = Path.Combine(Path.GetTempPath(), "offbeat-tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            path = Path.Combine(directory, LocalDatabase.FILE_NAME);
        }

        [TearDown]
        public void TearDown()
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(directory, recursive: true);
        }

        [Test]
        public void TestFreshDatabaseIsMigrated()
        {
            using var db = LocalDatabase.Open(path);

            Assert.That(File.Exists(path), Is.True);
            Assert.That(db.Version, Is.EqualTo(Migrations.ALL.Length));
            Assert.That(userVersion(db), Is.EqualTo(Migrations.ALL.Length));
        }

        [Test]
        public void TestReopeningIsANoOp()
        {
            using (var db = LocalDatabase.Open(path))
                db.SetSetting("audio.device", "Speakers");

            using (var db = LocalDatabase.Open(path))
            {
                Assert.That(db.Version, Is.EqualTo(Migrations.ALL.Length));
                Assert.That(db.GetSetting("audio.device"), Is.EqualTo("Speakers"), "data survives reopening");
            }
        }

        [Test]
        public void TestMigratesFromAnOlderVersion()
        {
            string[] v1 = { "CREATE TABLE a (x INTEGER) STRICT;" };
            string[] v2 = { v1[0], "ALTER TABLE a ADD COLUMN y TEXT;" };

            using (var db = LocalDatabase.Open(path, v1))
                Assert.That(db.Version, Is.EqualTo(1));

            using (var db = LocalDatabase.Open(path, v2))
            {
                Assert.That(db.Version, Is.EqualTo(2));
                Assert.DoesNotThrow(() => db.Use(c =>
                {
                    using var command = c.CreateCommand();
                    command.CommandText = "INSERT INTO a (x, y) VALUES (1, 'z')";
                    return command.ExecuteNonQuery();
                }));
            }
        }

        [Test]
        public void TestFailedMigrationLeavesNoTrace()
        {
            string[] broken = { "CREATE TABLE a (x INTEGER) STRICT;", "CREATE TABLE b (y INTEGER); THIS IS NOT SQL;" };

            Assert.Throws<SqliteException>(() => LocalDatabase.Open(path, broken).Dispose());

            using var db = LocalDatabase.Open(path, broken[..1]);
            Assert.That(db.Version, Is.EqualTo(1), "migration 1 committed, migration 2 rolled back");
            Assert.That(tableExists(db, "b"), Is.False, "nothing from the failed migration remains");
        }

        [Test]
        public void TestRefusesNewerDatabase()
        {
            using (LocalDatabase.Open(path, new[] { "SELECT 1;", "SELECT 1;" }))
            {
            }

            var e = Assert.Throws<InvalidOperationException>(() => LocalDatabase.Open(path, new[] { "SELECT 1;" }).Dispose());
            Assert.That(e!.Message, Does.Contain("newer"));
        }

        [Test]
        public void TestSettings()
        {
            using var db = LocalDatabase.Open(path);

            Assert.That(db.GetSetting("missing"), Is.Null);
            db.SetSetting("k", "1");
            db.SetSetting("k", "2");
            Assert.That(db.GetSetting("k"), Is.EqualTo("2"), "upsert");
        }

        [Test]
        public void TestUsesWalAndForeignKeys()
        {
            using var db = LocalDatabase.Open(path);

            Assert.That(pragma(db, "journal_mode"), Is.EqualTo("wal"));
            Assert.That(pragma(db, "foreign_keys"), Is.EqualTo(1L));
        }

        private static long userVersion(LocalDatabase db) => (long)pragma(db, "user_version")!;

        private static object? pragma(LocalDatabase db, string name) => db.Use(c =>
        {
            using var command = c.CreateCommand();
            command.CommandText = $"PRAGMA {name};";
            return command.ExecuteScalar();
        });

        private static bool tableExists(LocalDatabase db, string table) => db.Use(c =>
        {
            using var command = c.CreateCommand();
            command.CommandText = "SELECT count(*) FROM sqlite_master WHERE type = 'table' AND name = $name";
            command.Parameters.AddWithValue("$name", table);
            return (long)command.ExecuteScalar()! > 0;
        });
    }
}
