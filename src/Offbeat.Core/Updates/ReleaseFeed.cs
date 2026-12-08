using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;

namespace Offbeat.Core.Updates
{
    /// <summary>A published release: its version, its package and the package's checksum.</summary>
    public sealed record Release(Version Version, string Tag, Uri Package, long PackageSize, Uri Checksum, Uri Page);

    /// <summary>Releases as GitHub publishes them, and the version numbers they carry.</summary>
    public static class ReleaseFeed
    {
        /// <summary>The Windows package every release carries: the exe and its licences, zipped.</summary>
        public const string PACKAGE = "Offbeat-win-x64.zip";

        /// <summary>Its SHA-256, as <c>sha256sum</c> writes it ("hex  name").</summary>
        public const string CHECKSUM = PACKAGE + ".sha256";

        /// <summary>The largest package downloaded: far beyond the real one, so a bad feed can't fill the disk.</summary>
        public const long MAX_PACKAGE_BYTES = 300L * 1024 * 1024;

        public static readonly Uri LATEST = new Uri("https://api.github.com/repos/Dominicode-s/offbeat/releases/latest");

        /// <summary>
        /// A version from a tag or informational version: "v1.2.3", "1.2.3+commit". Null for anything else, and for
        /// pre-releases ("1.3.0-beta"), which aren't offered as updates.
        /// </summary>
        public static Version? ParseVersion(string? text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return null;

            string core = text.Trim().TrimStart('v', 'V').Split('+')[0];
            if (core.Contains('-', StringComparison.Ordinal))
                return null;

            var parts = core.Split('.');
            if (parts.Length != 3 || !parts.All(p => p.Length is > 0 and <= 9 && p.All(char.IsAsciiDigit)))
                return null;

            return new Version(int.Parse(parts[0], CultureInfo.InvariantCulture), int.Parse(parts[1], CultureInfo.InvariantCulture),
                int.Parse(parts[2], CultureInfo.InvariantCulture));
        }

        /// <summary>
        /// The release in GitHub's "latest release" answer, if it's a usable one: published, not a pre-release, a version
        /// tag, with both assets on github.com over https.
        /// </summary>
        /// <exception cref="FormatException">The answer isn't GitHub's release JSON.</exception>
        public static Release? ParseLatest(string json)
        {
            try
            {
                using var document = JsonDocument.Parse(json);
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                    throw new FormatException("Not a release.");

                if (root.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.True)
                    return null;
                if (root.TryGetProperty("prerelease", out var pre) && pre.ValueKind == JsonValueKind.True)
                    return null;

                string? tag = root.TryGetProperty("tag_name", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
                if (ParseVersion(tag) is not Version version)
                    return null;

                Uri? page = root.TryGetProperty("html_url", out var h) && h.ValueKind == JsonValueKind.String && Uri.TryCreate(h.GetString(), UriKind.Absolute, out var p) ? p : null;
                (Uri Url, long Size)? package = null, checksum = null;

                if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
                {
                    foreach (var asset in assets.EnumerateArray())
                    {
                        string? name = asset.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() : null;
                        string? url = asset.TryGetProperty("browser_download_url", out var u) && u.ValueKind == JsonValueKind.String ? u.GetString() : null;
                        long size = asset.TryGetProperty("size", out var s) && s.TryGetInt64(out long z) ? z : 0;
                        if (url == null || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || !IsGitHub(uri))
                            continue;

                        if (name == PACKAGE)
                            package = (uri, size);
                        else if (name == CHECKSUM)
                            checksum = (uri, size);
                    }
                }

                return package is var (packageUrl, packageSize) && checksum is var (checksumUrl, _) && page != null && packageSize is > 0 and <= MAX_PACKAGE_BYTES
                    ? new Release(version, tag!, packageUrl, packageSize, checksumUrl, page)
                    : null;
            }
            catch (JsonException e)
            {
                throw new FormatException("Not a release.", e);
            }
        }

        /// <summary>Downloads only come from GitHub, over https.</summary>
        public static bool IsGitHub(Uri uri) => uri.Scheme == Uri.UriSchemeHttps && (uri.Host == "github.com" || uri.Host.EndsWith(".github.com", StringComparison.Ordinal)
                                                                                     || uri.Host.EndsWith(".githubusercontent.com", StringComparison.Ordinal));

        /// <summary>The hash in a checksum file ("hex  name", or just the hex).</summary>
        /// <exception cref="FormatException">It isn't one.</exception>
        public static byte[] ParseChecksum(string text)
        {
            string hex = (text ?? string.Empty).Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? string.Empty;
            if (hex.Length != 64)
                throw new FormatException("Not a SHA-256 checksum.");
            return Convert.FromHexString(hex);
        }

        /// <summary>Whether <paramref name="file"/>'s SHA-256 is <paramref name="expected"/>.</summary>
        public static bool Matches(Stream file, byte[] expected)
        {
            ArgumentNullException.ThrowIfNull(file);
            ArgumentNullException.ThrowIfNull(expected);
            return CryptographicOperations.FixedTimeEquals(SHA256.HashData(file), expected);
        }
    }
}
