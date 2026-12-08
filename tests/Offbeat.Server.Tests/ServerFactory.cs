using System;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using NUnit.Framework;

namespace Offbeat.Server.Tests
{
    /// <summary>The server in-process, on the given database.</summary>
    public sealed class ServerFactory : WebApplicationFactory<Program>
    {
        private readonly string connectionString;
        private readonly bool migrate;

        /// <param name="connectionString">The database.</param>
        /// <param name="migrate">Whether to migrate on start, as the real server does.</param>
        public ServerFactory(string connectionString, bool migrate = false)
        {
            this.connectionString = connectionString;
            this.migrate = migrate;
        }

        /// <summary>Stands in for osu!, when set.</summary>
        public Auth.IOsuApi? Osu { get; init; }

        /// <summary>Configures sign-in (with a made-up osu! application).</summary>
        public bool SignIn { get; init; }

        /// <summary>The oldest client allowed to submit, if not any.</summary>
        public string? MinimumClientVersion { get; init; }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseSetting("Offbeat:Database", connectionString);
            builder.UseSetting("Offbeat:MigrateOnStart", migrate ? "true" : "false");

            if (SignIn)
            {
                builder.UseSetting("Offbeat:PublicUrl", "https://offbeat.test");
                builder.UseSetting("Offbeat:OsuClientId", "1234");
                builder.UseSetting("Offbeat:OsuClientSecret", "secret");
            }

            if (MinimumClientVersion != null)
                builder.UseSetting("Offbeat:MinimumClientVersion", MinimumClientVersion);

            if (Osu != null)
                builder.ConfigureServices(services => services.AddSingleton(Osu));
        }
    }

    /// <summary>
    /// A fresh, empty Postgres database for one test, on the server OFFBEAT_TEST_DATABASE points at (a connection string to
    /// any database there, with rights to create databases). Without it the test is skipped, unless
    /// OFFBEAT_REQUIRE_TEST_DATABASE=1 (CI's server job), when it fails.
    /// </summary>
    public sealed class TestDatabase : IDisposable
    {
        private readonly string admin;
        private readonly string name = "offbeat_test_" + Guid.NewGuid().ToString("N");

        public TestDatabase()
        {
            admin = Environment.GetEnvironmentVariable("OFFBEAT_TEST_DATABASE") ?? string.Empty;
            if (admin.Length == 0)
            {
                if (Environment.GetEnvironmentVariable("OFFBEAT_REQUIRE_TEST_DATABASE") == "1")
                    Assert.Fail("OFFBEAT_TEST_DATABASE isn't set.");
                Assert.Ignore("Needs Postgres: set OFFBEAT_TEST_DATABASE.");
            }

            using (var connection = new NpgsqlConnection(admin))
            {
                connection.Open();
                using var command = new NpgsqlCommand($"CREATE DATABASE {name}", connection);
                command.ExecuteNonQuery();
            }

            ConnectionString = new NpgsqlConnectionStringBuilder(admin) { Database = name }.ConnectionString;
        }

        public string ConnectionString { get; }

        public void Dispose()
        {
            NpgsqlConnection.ClearAllPools();
            using var connection = new NpgsqlConnection(admin);
            connection.Open();
            using var command = new NpgsqlCommand($"DROP DATABASE IF EXISTS {name} WITH (FORCE)", connection);
            command.ExecuteNonQuery();
        }
    }
}
