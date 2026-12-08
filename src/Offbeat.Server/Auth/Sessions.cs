using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Npgsql;

namespace Offbeat.Server.Auth
{
    /// <summary>Session tokens: "Authorization: Bearer {token}", stored hashed, lasting 180 days from last use.</summary>
    internal static class Sessions
    {
        /// <summary>The bearer token on a request, if there's one.</summary>
        public static string? BearerToken(HttpContext context)
        {
            string? header = context.Request.Headers.Authorization;
            const string prefix = "Bearer ";
            if (header == null || !header.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return null;

            string token = header[prefix.Length..].Trim();
            return token.Length is > 0 and <= 100 ? token : null;
        }

        /// <summary>The player a request is from, or null if it isn't from a live session (or they're banned). Extends the session.</summary>
        public static async Task<PlayerInfo?> AuthenticateAsync(HttpContext context, NpgsqlDataSource database, CancellationToken cancellation)
        {
            if (BearerToken(context) is not string token)
                return null;

            await using var command = database.CreateCommand("""
                UPDATE sessions s SET last_used = now(), expires_at = now() + $2
                FROM users u
                WHERE s.token_hash = $1 AND s.expires_at > now() AND u.id = s.user_id AND NOT u.banned
                RETURNING u.id, u.osu_id, u.username, u.country, u.global_rank
                """);
            command.Parameters.Add(new NpgsqlParameter { Value = Secrets.Hash(token) });
            command.Parameters.Add(new NpgsqlParameter { Value = AuthEndpoints.SESSION_LIFETIME });

            await using var reader = await command.ExecuteReaderAsync(cancellation).ConfigureAwait(false);
            return await reader.ReadAsync(cancellation).ConfigureAwait(false) ? AuthEndpoints.ReadPlayer(reader) : null;
        }
    }
}
