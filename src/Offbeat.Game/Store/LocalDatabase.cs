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
                    // The journal may hold the newest committed data: keep it with the copy, for recovery.
                    moveIfExists(path + "-wal", aside + "-wal");
                    moveIfExists(path + "-shm", aside + "-shm");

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

            LocalDatabase temporary;

            try
            {
                temporary = Open(":memory:", Migrations.ALL, isTemporary: true);
            }
            catch (Exception e) when (e is SqliteException or InvalidOperationException)
            {
                // A migration that fails even on an empty database is a bug that tests should have caught. Still don't
                // take the app down: an unmigrated in-memory database, where storage calls fail but nothing else does.
                temporary = Open(":memory:", Array.Empty<string>(), isTemporary: true);
                problem += $" (Also: {e.Message})";
            }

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
                // Closing can itself fail (e.g. rolling back a transaction a broken migration already ended); the original
                // error is the one that matters.
                try
                {
                    connection.Dispose();
                }
                catch (SqliteException)
                {
                }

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

        /// <summary>
        /// Whether the schema is in place. False only for the last-resort stand-in after a broken migration; then
        /// settings read as unset and writes are ignored rather than throwing.
        /// </summary>
        public bool IsUsable => Version > 0;

        /// <summary>Reads a setting, or null if it isn't set.</summary>
        public string? GetSetting(string key) => !IsUsable ? null : Use(c =>
        {
            using var command = c.CreateCommand();
            command.CommandText = "SELECT value FROM settings WHERE key = $key";
            command.Parameters.AddWithValue("$key", key);
            return command.ExecuteScalar() as string;
        });

        public void SetSetting(string key, string value)
        {
            if (IsUsable)
                setSetting(key, value);
        }

        private void setSetting(string key, string value) => Use(c =>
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
                string sql = migrations[version - 1];

                // A migration must not control the transaction itself: a COMMIT part-way through would keep what came before
                // it without recording the version, and every later launch would fail. Refuse before running anything.
                if (transaction_control.IsMatch(sql))
                    throw new InvalidOperationException($"Migration {version} contains transaction control (BEGIN/COMMIT/ROLLBACK/SAVEPOINT/RELEASE); migrations run inside a transaction of their own.");

                // Plain BEGIN/COMMIT/ROLLBACK rather than SqliteTransaction: a wrapper object can't cope with a transaction
                // that a broken migration already ended (its rollback-on-dispose then fails and keeps the file open).
                // IMMEDIATE takes the write lock up front, so two instances can't migrate at once.
                execute("BEGIN IMMEDIATE;");

                try
                {
                    // Another instance may have applied this migration while we waited for the lock.
                    if (userVersion(null) >= version)
                    {
                        execute("ROLLBACK;");
                        continue;
                    }

                    execute(sql);

                    // Backstop for anything the pattern above missed (e.g. END used as COMMIT).
                    if (inAutocommit)
                        throw new InvalidOperationException($"Migration {version} ended the transaction itself; migrations must not contain transaction control.");

                    using (var check = connection.CreateCommand())
                    {
                        check.CommandText = "PRAGMA foreign_key_check;";
                        using var reader = check.ExecuteReader();
                        if (reader.Read())
                            throw new InvalidOperationException($"Migration {version} left rows that violate a foreign key (table {reader.GetString(0)}).");
                    }

                    // PRAGMA doesn't take parameters; the value is an int from our own loop.
                    execute($"PRAGMA user_version = {version.ToString(CultureInfo.InvariantCulture)};");
                    execute("COMMIT;");
                }
                catch
                {
                    if (!inAutocommit)
                        execute("ROLLBACK;");
                    throw;
                }
            }
            Version = userVersion(null);
        }

        /// <summary>
        /// Statements that would end or nest the migration's transaction. Not END: trigger bodies legitimately end with it
        /// (END used as COMMIT is caught by the autocommit check instead).
        /// </summary>
        private static readonly System.Text.RegularExpressions.Regex transaction_control = new System.Text.RegularExpressions.Regex(
            @"(^|;)\s*(BEGIN|COMMIT|ROLLBACK|SAVEPOINT|RELEASE)\b",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

        private bool inAutocommit => SQLitePCL.raw.sqlite3_get_autocommit(connection.Handle) != 0;

        private int userVersion(SqliteTransaction? transaction)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "PRAGMA user_version;";
            return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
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

        private static void moveIfExists(string from, string to)
        {
            if (File.Exists(from))
                File.Move(from, to);
        }
    }
}
