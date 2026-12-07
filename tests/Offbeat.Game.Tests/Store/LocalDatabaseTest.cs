using System;
using System.IO;
using System.Linq;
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

        [Test]
        public void TestConcurrentFirstOpenMigratesOnce()
        {
            // Two instances starting at once (e.g. a double-click): one migrates, the other sees it done.
            string[] slow = { "CREATE TABLE a (x INTEGER) STRICT; WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < 200000) INSERT INTO a SELECT i FROM n;" };
            Exception? failure = null;

            var threads = new System.Threading.Thread[2];
            for (int i = 0; i < threads.Length; i++)
            {
                threads[i] = new System.Threading.Thread(() =>
                {
                    try
                    {
                        using var db = LocalDatabase.Open(path, slow);
                    }
                    catch (Exception e)
                    {
                        failure = e;
                    }
                });
                threads[i].Start();
            }

            foreach (var t in threads)
                t.Join();

            Assert.That(failure, Is.Null);
            using var check = LocalDatabase.Open(path, slow);
            Assert.That(count(check, "a"), Is.EqualTo(200000), "the migration ran exactly once");
        }

        [Test]
        public void TestTableRebuildKeepsChildRows()
        {
            // SQLite's documented way to change a column: rebuild the table. With foreign keys on during the migration,
            // dropping the parent would cascade-delete its children.
            string[] v1 =
            {
                "CREATE TABLE parent (id INTEGER PRIMARY KEY) STRICT; CREATE TABLE child (parent_id INTEGER NOT NULL REFERENCES parent (id) ON DELETE CASCADE) STRICT;",
            };
            string[] v2 =
            {
                v1[0],
                "CREATE TABLE parent_new (id INTEGER PRIMARY KEY, name TEXT) STRICT; INSERT INTO parent_new (id) SELECT id FROM parent; DROP TABLE parent; ALTER TABLE parent_new RENAME TO parent;",
            };

            using (var db = LocalDatabase.Open(path, v1))
            {
                exec(db, "INSERT INTO parent (id) VALUES (1); INSERT INTO child (parent_id) VALUES (1);");
            }

            using (var db = LocalDatabase.Open(path, v2))
                Assert.That(count(db, "child"), Is.EqualTo(1));
        }

        [Test]
        public void TestMigrationBreakingForeignKeysIsRejected()
        {
            string[] v1 = { "CREATE TABLE parent (id INTEGER PRIMARY KEY) STRICT; CREATE TABLE child (parent_id INTEGER NOT NULL REFERENCES parent (id)) STRICT;" };
            string[] v2 = { v1[0], "INSERT INTO child (parent_id) VALUES (42);" };

            using (LocalDatabase.Open(path, v1))
            {
            }

            Assert.Throws<InvalidOperationException>(() => LocalDatabase.Open(path, v2).Dispose());
            using var db = LocalDatabase.Open(path, v1);
            Assert.That(count(db, "child"), Is.Zero, "rolled back");
        }

        [Test]
        public void TestMigrationWithItsOwnCommitIsRejected()
        {
            string[] bad = { "CREATE TABLE a (x INTEGER) STRICT; COMMIT; CREATE TABLE b (y INTEGER) STRICT;" };
            var e = Assert.Throws<InvalidOperationException>(() => LocalDatabase.Open(path, bad).Dispose());
            Assert.That(e!.Message, Does.Contain("transaction control"));

            using var db = LocalDatabase.Open(path, Array.Empty<string>());
            Assert.That(db.Version, Is.Zero);
            Assert.That(tableExists(db, "a"), Is.False, "nothing ran");
        }

        [Test]
        public void TestTriggersAreAllowed()
        {
            string[] v1 = { "CREATE TABLE a (x INTEGER) STRICT; CREATE TABLE log (x INTEGER) STRICT; CREATE TRIGGER t AFTER INSERT ON a BEGIN INSERT INTO log VALUES (new.x); END;" };

            using var db = LocalDatabase.Open(path, v1);
            exec(db, "INSERT INTO a VALUES (5);");
            Assert.That(count(db, "log"), Is.EqualTo(1));
        }

        [Test]
        public void TestMigrationEndingTheTransactionKeepsTheRealError()
        {
            string[] bad = { "CREATE TABLE a (x INTEGER) STRICT; END;" };
            var e = Assert.Throws<InvalidOperationException>(() => LocalDatabase.Open(path, bad).Dispose());
            Assert.That(e!.Message, Does.Contain("ended the transaction"), "not hidden by a failed rollback");
        }

        [Test]
        public void TestUseAfterDisposeThrowsObjectDisposed()
        {
            var db = LocalDatabase.Open(path);
            db.Dispose();
            db.Dispose(); // twice is fine

            Assert.Throws<ObjectDisposedException>(() => db.GetSetting("k"));
        }

        [Test]
        public void TestCorruptFileIsSetAsideForApp()
        {
            File.WriteAllText(path, "this is not a database, just some text that is long enough to look like a header....");

            using var db = LocalDatabase.OpenForApp(path);

            Assert.That(db.IsTemporary, Is.False);
            Assert.That(db.Problem, Does.Contain("set aside"));
            Assert.That(Directory.GetFiles(directory, LocalDatabase.FILE_NAME + ".corrupt-*"), Has.Length.EqualTo(1));
            db.SetSetting("k", "v");
            Assert.That(db.GetSetting("k"), Is.EqualTo("v"), "the fresh database works");
        }

        [Test]
        public void TestNewerDatabaseFallsBackToTemporaryForApp()
        {
            using (var newer = LocalDatabase.Open(path, new string[Migrations.ALL.Length + 1].Select(_ => "SELECT 1;").ToArray()))
            {
            }

            using var db = LocalDatabase.OpenForApp(path);

            Assert.That(db.IsTemporary, Is.True);
            Assert.That(db.Problem, Does.Contain("newer"));
            db.SetSetting("k", "v");
            Assert.That(db.GetSetting("k"), Is.EqualTo("v"), "the app keeps working this session");
        }

        [Test]
        public void TestUnmigratedStandInIgnoresSettings()
        {
            using var db = LocalDatabase.Open(":memory:", Array.Empty<string>(), isTemporary: true);
            Assert.That(db.IsUsable, Is.False);
            Assert.DoesNotThrow(() => db.SetSetting("k", "v"));
            Assert.That(db.GetSetting("k"), Is.Null);
        }

        [Test]
        public void TestNormalOpenForAppHasNoProblem()
        {
            using var db = LocalDatabase.OpenForApp(path);
            Assert.That(db.Problem, Is.Null);
            Assert.That(db.IsTemporary, Is.False);
            Assert.That(db.JournalMode, Is.EqualTo("wal"));
        }

        private static long count(LocalDatabase db, string table) => db.Use(c =>
        {
            using var command = c.CreateCommand();
            command.CommandText = $"SELECT count(*) FROM {table}";
            return (long)command.ExecuteScalar()!;
        });

        private static void exec(LocalDatabase db, string sql) => db.Use(c =>
        {
            using var command = c.CreateCommand();
            command.CommandText = sql;
            return command.ExecuteNonQuery();
        });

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
