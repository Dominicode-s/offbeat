using System;
using System.Security.Cryptography;
using System.Text;

namespace Offbeat.Server.Auth
{
    /// <summary>Random secrets (session tokens, login IDs, OAuth states) and the hashes they're stored as.</summary>
    internal static class Secrets
    {
        /// <summary>256 random bits, URL-safe base64 without padding.</summary>
        public static string New() => base64UrlEncode(RandomNumberGenerator.GetBytes(32));

        /// <summary>What's stored instead of a secret: its SHA-256. A leaked database doesn't give out working tokens.</summary>
        public static byte[] Hash(string secret) => SHA256.HashData(Encoding.UTF8.GetBytes(secret));

        private static string base64UrlEncode(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }
}
