using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Offbeat.Core.Training
{
    /// <summary>
    /// Sharing plans: a share code (the whole plan, compressed, to paste anywhere) or a short published code (the plan
    /// kept on the server).
    /// </summary>
    public static class PlanShare
    {
        public const string PREFIX = "offbeat-plan:";

        /// <summary>The longest share code read (the largest valid plan's is a fraction of this).</summary>
        public const int MAX_CODE_LENGTH = 500_000;

        /// <summary>The most a share code may unpack to, so a crafted one can't balloon: over twice the largest valid plan.</summary>
        public const int MAX_JSON_BYTES = 1_000_000;

        /// <summary>Published codes: 8 characters with nothing easily misread (no 0/O, 1/I/L).</summary>
        public const string PUBLISHED_ALPHABET = "23456789ABCDEFGHJKMNPQRSTUVWXYZ";

        public const int PUBLISHED_LENGTH = 8;

        /// <summary>The plan as a share code. Drill seeds aren't shared: sessions pick their own.</summary>
        public static string Encode(TrainingPlan plan)
        {
            ArgumentNullException.ThrowIfNull(plan);
            byte[] json = Encoding.UTF8.GetBytes(PlanJson.Serialize(WithoutSeeds(plan)));

            using var packed = new MemoryStream();
            using (var deflate = new DeflateStream(packed, CompressionLevel.SmallestSize, leaveOpen: true))
                deflate.Write(json);

            return PREFIX + Convert.ToBase64String(packed.ToArray()).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }

        /// <summary>Reads a share code (surrounding whitespace and line breaks are fine).</summary>
        /// <exception cref="FormatException">It isn't one, or the plan in it isn't valid; the message says which.</exception>
        public static TrainingPlan Decode(string code)
        {
            ArgumentNullException.ThrowIfNull(code);

            // Generous room for line breaks from pasting, but not a whole clipboard copied for nothing.
            if (code.Length > MAX_CODE_LENGTH * 2)
                throw new FormatException("That share code is too long.");
            string text = string.Concat(code.Where(c => !char.IsWhiteSpace(c)));

            if (!text.StartsWith(PREFIX, StringComparison.OrdinalIgnoreCase))
                throw new FormatException("That isn't a plan share code: they start with \"" + PREFIX + "\".");
            if (text.Length > MAX_CODE_LENGTH)
                throw new FormatException("That share code is too long.");

            string body = text[PREFIX.Length..].Replace('-', '+').Replace('_', '/');
            body = body.PadRight(body.Length + (4 - body.Length % 4) % 4, '=');

            byte[] packed;
            try
            {
                packed = Convert.FromBase64String(body);
            }
            catch (FormatException)
            {
                throw new FormatException("That share code is damaged: check it was copied whole.");
            }

            byte[] json;
            try
            {
                using var deflate = new DeflateStream(new MemoryStream(packed), CompressionMode.Decompress);
                using var unpacked = new MemoryStream();
                var buffer = new byte[16 * 1024];
                int read;
                while ((read = deflate.Read(buffer)) > 0)
                {
                    if (unpacked.Length + read > MAX_JSON_BYTES)
                        throw new FormatException("That share code holds too much to be a plan.");
                    unpacked.Write(buffer, 0, read);
                }

                json = unpacked.ToArray();
            }
            catch (InvalidDataException)
            {
                throw new FormatException("That share code is damaged: check it was copied whole.");
            }

            try
            {
                return PlanJson.Deserialize(Encoding.UTF8.GetString(json));
            }
            catch (FormatException e) when (e.InnerException is System.Text.Json.JsonException)
            {
                // Not readable JSON: most likely cut short when copied (or from a newer Offbeat that writes plans differently).
                throw new FormatException("That share code is damaged: check it was copied whole, and that your Offbeat is up to date.", e);
            }
        }

        /// <summary>Whether <paramref name="text"/> looks like a published code (any case, spaces and dashes ignored).</summary>
        public static bool IsPublishedCode(string text, out string code)
        {
            ArgumentNullException.ThrowIfNull(text);
            code = string.Concat(text.Where(c => !char.IsWhiteSpace(c) && c != '-')).ToUpperInvariant();
            return code.Length == PUBLISHED_LENGTH && code.All(PUBLISHED_ALPHABET.Contains);
        }

        /// <summary>A new random published code.</summary>
        public static string NewPublishedCode() =>
            new string(Enumerable.Range(0, PUBLISHED_LENGTH).Select(_ => PUBLISHED_ALPHABET[RandomNumberGenerator.GetInt32(PUBLISHED_ALPHABET.Length)]).ToArray());

        /// <summary>The plan with every drill's seed cleared.</summary>
        public static TrainingPlan WithoutSeeds(TrainingPlan plan)
        {
            ArgumentNullException.ThrowIfNull(plan);
            return plan with
            {
                Sessions = plan.Sessions.Select(s => s with { Items = s.Items.Select(i => i with { Drill = i.Drill with { Seed = 0 } }).ToArray() }).ToArray(),
            };
        }
    }
}
