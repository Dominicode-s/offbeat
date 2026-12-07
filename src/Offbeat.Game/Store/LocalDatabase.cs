using System;
using System.Collections.Generic;
using System.Globalization;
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

        private readonly SqliteConnection connection;
        private readonly object gate = new object();

        private LocalDatabase(SqliteConnection connection)
        {
            this.connection = connection;
        }

        /// <summary>The schema version after migrating.</summary>
        public int Version { get; private set; }

        /// <summary>Opens (creating if needed) and migrates the database at <paramref name="path"/>.</summary>
        /// <exception cref="InvalidOperationException">The database is from a newer version of Offbeat.</exception>
        public static LocalDatabase Open(string path) => Open(path, Migrations.ALL);

        internal static LocalDatabase Open(string path, IReadOnlyList<string> migrations)
        {
            var builder = new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadWriteCreate, Pooling = false };
            var connection = new SqliteConnection(builder.ToString());
            connection.Open();

            try
            {
                var db = new LocalDatabase(connection);
                db.execute("PRAGMA journal_mode = WAL;");
                db.execute("PRAGMA foreign_keys = ON;");
                db.migrate(migrations);
                return db;
            }
            catch
            {
                connection.Dispose();
                throw;
            }
        }

        /// <summary>Runs <paramref name="work"/> with exclusive use of the connection.</summary>
        public T Use<T>(Func<SqliteConnection, T> work)
        {
            ArgumentNullException.ThrowIfNull(work);
            lock (gate)
                return work(connection);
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
                connection.Dispose();
        }

        private void migrate(IReadOnlyList<string> migrations)
        {
            int current = Convert.ToInt32(scalar("PRAGMA user_version;"), CultureInfo.InvariantCulture);

            if (current > migrations.Count)
            {
                throw new InvalidOperationException(
                    $"The database is at schema version {current}, but this version of Offbeat only knows {migrations.Count}. "
                    + "It was probably written by a newer Offbeat; update, or move the file aside to start fresh.");
            }

            for (int version = current + 1; version <= migrations.Count; version++)
            {
                using var transaction = connection.BeginTransaction();
                using (var command = connection.CreateCommand())
                {
                    command.Transaction = transaction;
                    // PRAGMA doesn't take parameters; the value is an int from our own loop.
                    command.CommandText = migrations[version - 1] + $"\nPRAGMA user_version = {version.ToString(CultureInfo.InvariantCulture)};";
                    command.ExecuteNonQuery();
                }

                transaction.Commit();
            }

            Version = migrations.Count;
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
    }
}
