using System;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.DependencyInjection;

namespace Offbeat.Server
{
    /// <summary>Per-address limits on the endpoints anyone can call without signing in.</summary>
    internal static class RateLimits
    {
        public const string AUTH_START = "auth-start";
        public const string AUTH_POLL = "auth-poll";
        public const string RUNS = "runs";
        public const string READS = "reads";
        public const string LOGS = "logs";

        /// <summary>Submissions an hour from one address: several players sharing a connection, playing flat out.</summary>
        public const int RUNS_PER_ADDRESS_PER_HOUR = 600;

        /// <summary>Submissions an hour from one player: well past a 10 s speed test played back to back.</summary>
        public const int RUNS_PER_PLAYER_PER_HOUR = 300;

        public static void Add(IServiceCollection services) => services.AddRateLimiter(o =>
        {
            o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            o.AddPolicy(AUTH_START, context => perAddress(context, 10));
            o.AddPolicy(AUTH_POLL, context => perAddress(context, 120));

            // Leaderboards and following: plenty for browsing, not for scraping or hammering the database.
            o.AddPolicy(READS, context => perAddress(context, 240));

            // Run logs are the largest answers: enough to race, not to scrape every run.
            o.AddPolicy(LOGS, context => perAddress(context, 20));

            // Submissions: per address here (a made-up header can't make a new bucket); per player is checked in the endpoint.
            o.AddPolicy(RUNS, context => RateLimitPartition.GetFixedWindowLimiter(
                context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = RUNS_PER_ADDRESS_PER_HOUR, Window = TimeSpan.FromHours(1), QueueLimit = 0 }));
        });

        /// <summary><paramref name="perMinute"/> requests a minute from each address (the real one, behind a trusted proxy).</summary>
        private static RateLimitPartition<string> perAddress(HttpContext context, int perMinute) =>
            RateLimitPartition.GetFixedWindowLimiter(context.Connection.RemoteIpAddress?.ToString() ?? "unknown", _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = perMinute,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
            });
    }
}
