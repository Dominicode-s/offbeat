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

        public static void Add(IServiceCollection services) => services.AddRateLimiter(o =>
        {
            o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            o.AddPolicy(AUTH_START, context => perAddress(context, 10));
            o.AddPolicy(AUTH_POLL, context => perAddress(context, 120));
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
