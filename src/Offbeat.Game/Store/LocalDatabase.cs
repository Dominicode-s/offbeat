using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Microsoft.Data.Sqlite;

namespace Offbeat.Game.Store
{
    /// <summary>
    /// The local SQLite database (runs, offsets, profiles, settings), in Offbeat's app data folder. Opening it
    /// applies any pending migrations; opening an up-to-date database changes nothing.
    /// </summary>
    /// <remarks>
    /// One connection, shared and serialised with a lock: the database is small and accessed from few threads.
    /// The schema version is SQLite's <c>user_version</c>, updated in the same transaction as each migration, so a
    /// migration either applies completely or not at all.
    /// </remarks>
    public sealed class LocalDatabase : IDisposable
    {
        public const string FILE_NAME = "offbeat.db";

        /// <summary>Seconds to wait for another process holding a lock before giving up.</summary>
        private const int busy_timeout_seconds = 5;

        private const int sqlite_corrupt = 11;
        private const int sqlite_notadb = 26;

        private readonly SqliteConnection connection;
        private readonly object gate = new object();
        private bool disposed;

        private LocalDatabase(SqliteConnection connection, bool isTemporary)
        {
            this.connection = connection;
            IsTemporary = isTemporary;
        }

        /// <summary>The schema version after migrating.</summary>
        public int Version { get; private set; }

        /// <summary>True if this is an in-memory stand-in: nothing written to it survives the session.</summary>
        public bool IsTemporary { get; }

        /// <summary>A user-facing explanation if the database couldn't be opened normally (see <see cref="OpenForApp"/>); otherwise null.</summary>
        public string? Problem { get; private set; }

        /// <summary>The journal mode SQLite actually used ("wal" normally; some file systems refuse it).</summary>
        public string JournalMode { get; private set; } = string.Empty;

        /// <summary>Opens (creating if needed) and migrates the database at <paramref name="path"/>.</summary>
        /// <exception cref="InvalidOperationException">The database is from a newer version of Offbeat.</exception>
        /// <exception cref="SqliteException">The file can't be opened or migrated.</exception>
        public static LocalDatabase Open(string path) => Open(path, Migrations.ALL);

        /// <summary>
        /// Opens the database at <paramref name="path"/> for the app, never throwing: a corrupt file is moved aside and
        /// replaced; any other problem gives a temporary in-memory database so the app still runs.
        /// </summary>
        /// <param name="path">The database file.</param>
        /// <remarks>When the result isn't the normal on-disk database, <see cref="Problem"/> explains why.</remarks>
        public static LocalDatabase OpenForApp(string path)
        {
            string problem;

            try
            {
                return Open(path);
            }
            catch (SqliteException e) when (e.SqliteErrorCode is sqlite_corrupt or sqlite_notadb)
            {
                string aside = $"{path}.corrupt-{DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}";

                try
                {
                    SqliteConnection.ClearAllPools();
                    File.Move(path, aside);
                    deleteIfExists(path + "-wal");
                    deleteIfExists(path + "-shm");

                    var fresh = Open(path);
                    fresh.Problem = $"The progress database was damaged and has been set aside as {Path.GetFileName(aside)}. Starting fresh.";
                    return fresh;
                }
                catch (Exception retry) when (retry is IOException or UnauthorizedAccessException or SqliteException)
                {
                    problem = $"The progress database is damaged and couldn't be replaced ({retry.Message}). Progress won't be saved this session.";
                }
            }
            catch (InvalidOperationException e)
            {
                problem = e.Message + " Progress won't be saved this session.";
            }
            catch (SqliteException e)
            {
                problem = $"The progress database couldn't be opened ({e.Message}). Progress won't be saved this session.";
            }

            var temporary = Open(":memory:", Migrations.ALL, isTemporary: true);
            temporary.Problem = problem;
            return temporary;
        }

        internal static LocalDatabase Open(string path, IReadOnlyList<string> migrations, bool isTemporary = false)
        {
            var builder = new SqliteConnectionStringBuilder
            {
                DataSource = path,
                Mode = SqliteOpenMode.ReadWriteCreate,
                Pooling = false,
                DefaultTimeout = busy_timeout_seconds,
            };

            var connection = new SqliteConnection(builder.ToString());
            connection.Open();

            try
            {
                var db = new LocalDatabase(connection, isTemporary);
                db.JournalMode = Convert.ToString(db.scalar("PRAGMA journal_mode = WAL;"), CultureInfo.InvariantCulture) ?? string.Empty;
                db.migrate(migrations);
                db.execute("PRAGMA foreign_keys = ON;");
                return db;
            }
            catch
            {
                connection.Dispose();
                throw;
            }
        }

        /// <summary>Runs <paramref name="work"/> with exclusive use of the connection.</summary>
        /// <exception cref="ObjectDisposedException">The database has been closed.</exception>
        public T Use<T>(Func<SqliteConnection, T> work)
        {
            ArgumentNullException.ThrowIfNull(work);

            lock (gate)
            {
                ObjectDisposedException.ThrowIf(disposed, this);
                return work(connection);
            }
        }

        /// <summary>Reads a setting, or null if it isn't set.</summary>
        public string? GetSetting(string key) => Use(c =>
        {
            using var command = c.CreateCommand();
            command.CommandText = "SELECT value FROM settings WHERE key = $key";
            command.Parameters.AddWithValue("$key", key);
            return command.ExecuteScalar() as string;
        });

        public void SetSetting(string key, string value) => Use(c =>
        {
            using var command = c.CreateCommand();
            command.CommandText = "INSERT INTO settings (key, value) VALUES ($key, $value) ON CONFLICT (key) DO UPDATE SET value = excluded.value";
            command.Parameters.AddWithValue("$key", key);
            command.Parameters.AddWithValue("$value", value);
            return command.ExecuteNonQuery();
        });

        public void Dispose()
        {
            lock (gate)
            {
                if (disposed)
                    return;

                disposed = true;
                connection.Dispose();
            }
        }

        private void migrate(IReadOnlyList<string> migrations)
        {
            int current = userVersion(null);

            if (current > migrations.Count)
            {
                throw new InvalidOperationException(
                    $"The progress database is at schema version {current}, but this version of Offbeat only knows {migrations.Count}: "
                    + "it was probably written by a newer Offbeat.");
            }

            if (current == migrations.Count)
            {
                Version = current;
                return;
            }

            // Foreign keys can't be switched off inside a transaction, and table rebuilds (SQLite's recommended way to
            // change a column) would otherwise cascade-delete child rows. Off for the duration; checked before each commit.
            execute("PRAGMA foreign_keys = OFF;");

            for (int version = current + 1; version <= migrations.Count; version++)
            {
                // BEGIN IMMEDIATE: takes the write lock up front, so two instances can't migrate at once.
                using var transaction = connection.BeginTransaction(deferred: false);

                // Another instance may have applied this migration while we waited for the lock.
                if (userVersion(transaction) >= version)
                {
                    transaction.Rollback();
                    continue;
                }

                run(transaction, migrations[version - 1]);

                // A migration must not end the transaction itself (COMMIT, END, ROLLBACK): what it did before that would be
                // kept without the version being recorded, and every later launch would fail.
                if (SQLitePCL.raw.sqlite3_get_autocommit(connection.Handle) != 0)
                    throw new InvalidOperationException($"Migration {version} ended the transaction itself; migrations must not contain transaction control.");

                using (var check = connection.CreateCommand())
                {
                    check.Transaction = transaction;
                    check.CommandText = "PRAGMA foreign_key_check;";
                    using var reader = check.ExecuteReader();
                    if (reader.Read())
                        throw new InvalidOperationException($"Migration {version} left rows that violate a foreign key (table {reader.GetString(0)}).");
                }

                // PRAGMA doesn't take parameters; the value is an int from our own loop.
                run(transaction, $"PRAGMA user_version = {version.ToString(CultureInfo.InvariantCulture)};");
                transaction.Commit();
            }

            Version = userVersion(null);
        }

        private int userVersion(SqliteTransaction? transaction)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "PRAGMA user_version;";
            return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
        }

        private void run(SqliteTransaction transaction, string sql)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = sql;
            command.ExecuteNonQuery();
        }

        private void execute(string sql)
        {
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.ExecuteNonQuery();
        }

        private object? scalar(string sql)
        {
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            return command.ExecuteScalar();
        }

        private static void deleteIfExists(string path)
        {
            if (File.Exists(path))
                File.Delete(path);
        }
    }
}
