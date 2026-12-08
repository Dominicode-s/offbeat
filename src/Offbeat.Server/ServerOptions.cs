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

        /// <summary>Whether to bring the schema up to date when the server starts (before it serves anything). On unless testing.</summary>
        public bool MigrateOnStart { get; set; } = true;

        /// <summary>The oldest client version allowed to submit runs (e.g. "0.3.0"). Empty for any.</summary>
        public string MinimumClientVersion { get; set; } = string.Empty;
    }
}
