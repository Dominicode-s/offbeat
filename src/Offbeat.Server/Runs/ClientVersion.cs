using System;

namespace Offbeat.Server.Runs
{
    /// <summary>Client versions, as the client reports them ("1.2.3", maybe with "+commit" or "-pre").</summary>
    internal static class ClientVersion
    {
        /// <summary>Whether <paramref name="client"/> is at least <paramref name="minimum"/>. An empty minimum lets anything through; an unreadable client version doesn't.</summary>
        public static bool IsAtLeast(string? client, string minimum)
        {
            if (string.IsNullOrWhiteSpace(minimum))
                return true;

            return parse(client) is Version c && parse(minimum) is Version m && c >= m;
        }

        private static Version? parse(string? text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return null;

            string core = text.Split('+', '-')[0].Trim();
            return Version.TryParse(core, out var v) ? new Version(v.Major, v.Minor, Math.Max(0, v.Build)) : null;
        }
    }
}
