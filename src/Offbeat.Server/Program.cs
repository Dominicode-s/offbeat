using System;
using System.Net;
using System.Reflection;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Npgsql;
using Offbeat.Core.Drills;

namespace Offbeat.Server
{
    public partial class Program
    {
        /// <param name="args">Server settings, or <c>admin …</c> for moderation (see <see cref="Admin.AdminCli.USAGE"/>).</param>
        public static async Task<int> Main(string[] args)
        {
            if (args.Length > 0 && args[0] == "admin")
            {
                // Same configuration as the server, without serving anything.
                await using var admin = Build(Array.Empty<string>());
                var database = admin.Services.GetRequiredService<NpgsqlDataSource>();

                // Only if the server would have: someone applying schema changes by hand has turned it off.
                if (admin.Services.GetRequiredService<IOptions<ServerOptions>>().Value.MigrateOnStart)
                    await admin.Services.GetRequiredService<Migrator>().MigrateAsync().ConfigureAwait(false);

                // In the container everyone is "app": OFFBEAT_ADMIN names the moderator for the audit log.
                string actor = "admin:" + (Environment.GetEnvironmentVariable("OFFBEAT_ADMIN") is { Length: > 0 } name ? name : Environment.UserName);
                return await Admin.AdminCli.RunAsync(args[1..], database, Console.Out, actor).ConfigureAwait(false);
            }

            var app = Build(args);
            await app.RunAsync().ConfigureAwait(false);
            return 0;
        }

        /// <summary>The configured server, not yet started (tests start it themselves).</summary>
        public static WebApplication Build(string[] args)
        {
            var builder = WebApplication.CreateBuilder(args);

            builder.Services.AddOptions<ServerOptions>()
                   .Bind(builder.Configuration.GetSection(ServerOptions.SECTION))
                   .ValidateDataAnnotations()
                   .ValidateOnStart();

            builder.Services.AddSingleton(services => NpgsqlDataSource.Create(services.GetRequiredService<IOptions<ServerOptions>>().Value.Database));
            builder.Services.AddSingleton<Migrator>();
            builder.Services.AddHostedService<MigrateOnStart>();
            builder.Services.ConfigureHttpJsonOptions(o =>
            {
                o.SerializerOptions.TypeInfoResolverChain.Insert(0, ServerJsonContext.Default);
                o.SerializerOptions.TypeInfoResolverChain.Insert(1, Auth.AuthJsonContext.Default);
                o.SerializerOptions.TypeInfoResolverChain.Insert(2, Runs.RunJsonContext.Default);
                o.SerializerOptions.TypeInfoResolverChain.Insert(3, Boards.BoardJsonContext.Default);
                o.SerializerOptions.TypeInfoResolverChain.Insert(4, Challenges.ChallengeJsonContext.Default);
                o.SerializerOptions.TypeInfoResolverChain.Insert(5, Plans.PlanJsonContext.Default);
            });
            builder.Services.AddHttpClient<Auth.IOsuApi, Auth.OsuApi>(c => c.Timeout = TimeSpan.FromSeconds(15));
            RateLimits.Add(builder.Services);

            // TLS is the reverse proxy's job: believe its forwarded headers, and only its.
            builder.Services.Configure<ForwardedHeadersOptions>(o =>
            {
                o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
                o.KnownProxies.Clear();
                o.KnownIPNetworks.Clear();
            });
            builder.Services.AddOptions<ForwardedHeadersOptions>().Configure<IOptions<ServerOptions>>((forwarded, server) =>
            {
                // With no trusted proxy the middleware would believe anyone's headers: believe nobody's instead.
                if (server.Value.TrustedProxies.Count == 0)
                {
                    forwarded.ForwardedHeaders = ForwardedHeaders.None;
                    return;
                }

                foreach (string proxy in server.Value.TrustedProxies)
                {
                    if (proxy.Contains('/', StringComparison.Ordinal))
                        forwarded.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(proxy));
                    else
                        forwarded.KnownProxies.Add(IPAddress.Parse(proxy));
                }
            });

            var app = builder.Build();
            app.UseForwardedHeaders();
            app.UseRateLimiter();
            Auth.AuthEndpoints.Map(app);
            Runs.RunEndpoints.Map(app);
            Boards.BoardEndpoints.Map(app);
            Challenges.Weekly.Map(app);
            Plans.PlanEndpoints.Map(app);

            app.MapGet("/healthz", async (NpgsqlDataSource database) =>
            {
                try
                {
                    await using var command = database.CreateCommand("SELECT 1");
                    await command.ExecuteScalarAsync().ConfigureAwait(false);
                    return Results.Ok(new Health("ok", "ok"));
                }
                catch (NpgsqlException)
                {
                    return Results.Json(new Health("degraded", "unreachable"), ServerJsonContext.Default.Health, statusCode: StatusCodes.Status503ServiceUnavailable);
                }
            });

            app.MapGet("/v1/version", (IOptions<ServerOptions> options) => Results.Ok(new VersionInfo(
                SERVER_VERSION,
                DrillSpec.CURRENT_VERSION,
                DrillLog.FORMAT_VERSION,
                options.Value.MinimumClientVersion)));

            return app;
        }

        /// <summary>This server's version, from the build.</summary>
        public static readonly string SERVER_VERSION =
            typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";
    }

    public sealed record Health(string Status, string Database);

    /// <summary>What the server speaks, so a client can tell whether it may submit.</summary>
    /// <param name="Server">The server's version.</param>
    /// <param name="DrillSpecVersion">The newest drill generator version it can re-score.</param>
    /// <param name="DrillLogVersion">The tap log format it reads.</param>
    /// <param name="MinimumClientVersion">The oldest client allowed to submit, or empty for any.</param>
    public sealed record VersionInfo(string Server, int DrillSpecVersion, int DrillLogVersion, string MinimumClientVersion);

    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
    [JsonSerializable(typeof(Health))]
    [JsonSerializable(typeof(VersionInfo))]
    internal sealed partial class ServerJsonContext : JsonSerializerContext
    {
    }
}
