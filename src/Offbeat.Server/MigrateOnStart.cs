using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Offbeat.Server
{
    /// <summary>
    /// Migrates the schema as the server starts. Hosted services start before the server listens, so nothing is served
    /// from a database that isn't ready, and a failure stops start-up.
    /// </summary>
    internal sealed class MigrateOnStart : IHostedService
    {
        private readonly Migrator migrator;
        private readonly IOptions<ServerOptions> options;

        public MigrateOnStart(Migrator migrator, IOptions<ServerOptions> options)
        {
            this.migrator = migrator;
            this.options = options;
        }

        public Task StartAsync(CancellationToken cancellationToken) =>
            options.Value.MigrateOnStart ? migrator.MigrateAsync(cancellationToken) : Task.CompletedTask;

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
