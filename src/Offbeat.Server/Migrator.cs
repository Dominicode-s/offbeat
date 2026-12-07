using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Offbeat.Server
{
    /// <summary>A schema change: <c>Migrations/0001_name.sql</c>, applied once, in order.</summary>
    internal sealed record Migration(int Version, string Name, string Sql);

    /// <summary>
    /// Brings the database schema up to date on start-up. Each migration runs in its own transaction, and an advisory lock
    /// means two server instances starting together don't both try. Never edit a migration that has shipped: add one.
    /// </summary>
    internal sealed partial class Migrator
    {
        /// <summary>The advisory lock key: "OBMG" as an integer, so it won't collide with anything else using one.</summary>
        private const long lock_key = 0x4F424D47;

        private readonly NpgsqlDataSource database;
        private readonly ILogger<Migrator> logger;

        public Migrator(NpgsqlDataSource database, ILogger<Migrator> logger)
        {
            this.database = database;
            this.logger = logger;
        }

        /// <summary>The migrations built into this server, in order.</summary>
        /// <exception cref="InvalidOperationException">They aren't numbered 1, 2, 3… without gaps.</exception>
        public static IReadOnlyList<Migration> All()
        {
            var assembly = typeof(Migrator).Assembly;
            const string prefix = "Offbeat.Server.Migrations.";

            var migrations = assembly.GetManifestResourceNames()
                                     .Where(n => n.StartsWith(prefix, StringComparison.Ordinal) && n.EndsWith(".sql", StringComparison.Ordinal))
                                     .Select(n => load(assembly, n, n[prefix.Length..^4]))
                                     .OrderBy(m => m.Version)
                                     .ToList();

            for (int i = 0; i < migrations.Count; i++)
            {
                if (migrations[i].Version != i + 1)
                    throw new InvalidOperationException($"Migrations must be numbered 1, 2, 3… without gaps; found {migrations[i].Version} at position {i + 1}.");
            }

            return migrations;
        }

        /// <summary>Applies whatever hasn't been.</summary>
        /// <returns>The versions applied now.</returns>
        /// <exception cref="InvalidOperationException">The database is newer than this server.</exception>
        public async Task<IReadOnlyList<int>> MigrateAsync(CancellationToken cancellation = default)
        {
            var migrations = All();
            var applied = new List<int>();

            await using var connection = await database.OpenConnectionAsync(cancellation).ConfigureAwait(false);
            await execute(connection, null, $"SELECT pg_advisory_lock({lock_key})", cancellation).ConfigureAwait(false);

            try
            {
                await execute(connection, null, """
                    CREATE TABLE IF NOT EXISTS schema_migrations (
                        version    integer PRIMARY KEY,
                        name       text NOT NULL,
                        applied_at timestamptz NOT NULL DEFAULT now()
                    )
                    """, cancellation).ConfigureAwait(false);

                var done = new HashSet<int>();
                await using (var command = new NpgsqlCommand("SELECT version FROM schema_migrations", connection))
                await using (var reader = await command.ExecuteReaderAsync(cancellation).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(cancellation).ConfigureAwait(false))
                        done.Add(reader.GetInt32(0));
                }

                int newest = done.Count == 0 ? 0 : done.Max();
                if (newest > migrations.Count)
                    throw new InvalidOperationException($"The database is at schema version {newest}, newer than this server knows ({migrations.Count}). Update the server.");

                foreach (var migration in migrations.Where(m => !done.Contains(m.Version)))
                {
                    await using var transaction = await connection.BeginTransactionAsync(cancellation).ConfigureAwait(false);
                    await execute(connection, transaction, migration.Sql, cancellation).ConfigureAwait(false);

                    await using (var record = new NpgsqlCommand("INSERT INTO schema_migrations (version, name) VALUES ($1, $2)", connection, transaction))
                    {
                        record.Parameters.Add(new NpgsqlParameter { Value = migration.Version });
                        record.Parameters.Add(new NpgsqlParameter { Value = migration.Name });
                        await record.ExecuteNonQueryAsync(cancellation).ConfigureAwait(false);
                    }

                    await transaction.CommitAsync(cancellation).ConfigureAwait(false);
                    applied.Add(migration.Version);
                    logMigrated(logger, migration.Version, migration.Name);
                }
            }
            finally
            {
                await execute(connection, null, $"SELECT pg_advisory_unlock({lock_key})", CancellationToken.None).ConfigureAwait(false);
            }

            return applied;
        }

        private static async Task execute(NpgsqlConnection connection, NpgsqlTransaction? transaction, string sql, CancellationToken cancellation)
        {
            // No timeout: a migration (or waiting for another server's) can take as long as it takes; start-up can be cancelled.
            await using var command = new NpgsqlCommand(sql, connection, transaction) { CommandTimeout = 0 };
            await command.ExecuteNonQueryAsync(cancellation).ConfigureAwait(false);
        }

        private static Migration load(Assembly assembly, string resource, string fileName)
        {
            var match = fileNamePattern().Match(fileName);
            if (!match.Success)
                throw new InvalidOperationException($"Migration file \"{fileName}.sql\" should be named like 0001_initial.sql.");

            using var stream = assembly.GetManifestResourceStream(resource)!;
            using var reader = new StreamReader(stream);
            return new Migration(int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture), match.Groups[2].Value, reader.ReadToEnd());
        }

        [GeneratedRegex(@"^(\d{4})_([a-z0-9_]+)$")]
        private static partial Regex fileNamePattern();

        [LoggerMessage(Level = LogLevel.Information, Message = "Applied schema migration {Version} ({Name}).")]
        private static partial void logMigrated(ILogger logger, int version, string name);
    }
}
