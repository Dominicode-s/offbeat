using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;

namespace Offbeat.Server
{
    /// <summary>
    /// The server's settings, from the "Offbeat" configuration section: in Docker, environment variables such as
    /// <c>Offbeat__Database</c>.
    /// </summary>
    public sealed class ServerOptions
    {
        public const string SECTION = "Offbeat";

        /// <summary>The Postgres connection string.</summary>
        [Required]
        public string Database { get; set; } = string.Empty;

        /// <summary>
        /// Addresses (e.g. 172.30.0.1) or networks (e.g. 172.30.0.0/24) of the reverse proxies in front of the server, which
        /// handle TLS. Only their X-Forwarded-For and X-Forwarded-Proto are believed; empty means nobody's are.
        /// </summary>
        public List<string> TrustedProxies { get; set; } = new List<string>();

        /// <summary>
        /// The server's public address, as players reach it through the reverse proxy (e.g. https://offbeat.example.com).
        /// osu! sends sign-ins back to {PublicUrl}/v1/auth/callback, which must be the osu! application's callback URL exactly.
        /// </summary>
        public string PublicUrl { get; set; } = string.Empty;

        /// <summary>The osu! OAuth application's client ID (from osu! account settings → OAuth).</summary>
        public string OsuClientId { get; set; } = string.Empty;

        /// <summary>Its client secret. Only ever on the server.</summary>
        public string OsuClientSecret { get; set; } = string.Empty;

        /// <summary>Whether sign-in is set up.</summary>
        public bool SignInConfigured => PublicUrl.Length > 0 && OsuClientId.Length > 0 && OsuClientSecret.Length > 0;

        /// <summary>The callback osu! redirects to.</summary>
        public string CallbackUrl => PublicUrl.TrimEnd('/') + "/v1/auth/callback";

        /// <summary>Whether to bring the schema up to date when the server starts (before it serves anything). On unless testing.</summary>
        public bool MigrateOnStart { get; set; } = true;

        /// <summary>The oldest client version allowed to submit runs (e.g. "0.3.0"). Empty for any.</summary>
        public string MinimumClientVersion { get; set; } = string.Empty;
    }
}
