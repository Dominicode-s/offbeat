using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Offbeat.Core.Drills;
using Offbeat.Game.Store;

namespace Offbeat.Game.Progress
{
    /// <summary>
    /// Runs and offset results as CSV, for spreadsheets. Times are ISO 8601 in UTC, numbers use a dot for decimals, and
    /// text that a spreadsheet would treat as a formula is made safe.
    /// </summary>
    public static class CsvExport
    {
        private static readonly CultureInfo invariant = CultureInfo.InvariantCulture;

        public static string Runs(IEnumerable<StoredRun> runs, IReadOnlyDictionary<long, string> profileNames)
        {
            ArgumentNullException.ThrowIfNull(runs);
            ArgumentNullException.ThrowIfNull(profileNames);

            var csv = new StringBuilder();
            line(csv, "played_at", "drill", "drill_type", "spec", "od", "completed", "accuracy", "keyed_accuracy", "unstable_rate", "mean_error_ms",
                "max_combo", "great", "ok", "meh", "miss", "wrong_keys", "stray_taps", "taps", "taps_per_second", "top_bpm", "profile");

            foreach (var run in runs)
            {
                var s = run.Summary;
                line(csv,
                    time(run.CreatedAt), text(run.Spec.Describe()), text(run.Spec.GetType().Name.Replace("Drill", string.Empty, StringComparison.Ordinal)),
                    text(DrillJson.Serialize(run.Spec)), number(run.OverallDifficulty), s.Completed ? "1" : "0", number(s.Accuracy), number(s.KeyedAccuracy),
                    number(s.UnstableRate), number(s.MeanErrorMs), whole(s.MaxCombo), whole(s.Great), whole(s.Ok), whole(s.Meh), whole(s.Miss),
                    whole(s.WrongKeys), whole(s.StrayTaps), whole(s.Taps), number(s.TapsPerSecond), number(s.TopBpm),
                    text(run.ProfileId is long id && profileNames.TryGetValue(id, out string? name) ? name : string.Empty));
            }

            return csv.ToString();
        }

        public static string Offsets(IEnumerable<OffsetResult> results, IReadOnlyDictionary<long, string> profileNames)
        {
            ArgumentNullException.ThrowIfNull(results);
            ArgumentNullException.ThrowIfNull(profileNames);

            var csv = new StringBuilder();
            line(csv, "tested_at", "profile", "mode", "bpm", "mean_error_ms", "median_error_ms", "sd_ms", "unstable_rate", "ci95_halfwidth_ms",
                "taps_used", "taps_counted", "settled", "recommended_stable", "recommended_lazer", "audio_device");

            foreach (var r in results)
            {
                line(csv,
                    time(r.CreatedAt), text(profileNames.TryGetValue(r.ProfileId, out string? name) ? name : string.Empty), r.Mode.ToString(),
                    number(r.Bpm), number(r.MeanNanos / 1e6), number(r.MedianNanos / 1e6), number(r.StandardDeviationNanos / 1e6), number(r.UnstableRate),
                    double.IsFinite(r.ConfidenceHalfWidthNanos) ? number(r.ConfidenceHalfWidthNanos / 1e6) : string.Empty,
                    whole(r.TapsUsed), whole(r.TapsCounted), r.Settled ? "1" : "0", whole(r.RecommendedStable), whole(r.RecommendedLazer),
                    text(r.Device?.Name ?? string.Empty));
            }

            return csv.ToString();
        }

        /// <summary>Where exports go: an Offbeat folder in the player's Documents.</summary>
        public static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Offbeat");

        /// <summary>
        /// Writes <paramref name="content"/> to a new dated file in <paramref name="folder"/> (UTF-8 with a BOM, so Excel reads
        /// it right). Never overwrites: a second export in the same second gets "-2", and so on.
        /// </summary>
        /// <returns>The file's path.</returns>
        public static string Write(string folder, string name, string content, DateTimeOffset now)
        {
            Directory.CreateDirectory(folder);
            string stem = $"{name}-{now.ToLocalTime().ToString("yyyy-MM-dd-HHmmss", invariant)}";
            byte[] bytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true).GetPreamble()
                                                                                  .Concat(Encoding.UTF8.GetBytes(content)).ToArray();

            for (int n = 1; ; n++)
            {
                string path = Path.Combine(folder, n == 1 ? $"{stem}.csv" : $"{stem}-{n.ToString(invariant)}.csv");
                if (File.Exists(path))
                    continue;

                try
                {
                    using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
                    file.Write(bytes);
                    return path;
                }
                catch (IOException) when (File.Exists(path) && n < 100)
                {
                    // Taken between the check and the write: try the next name.
                }
            }
        }

        private static void line(StringBuilder csv, params string[] fields)
        {
            csv.AppendJoin(',', fields);
            csv.Append("\r\n");
        }

        private static string time(DateTimeOffset at) => at.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", invariant);

        private static string number(double value) => double.IsFinite(value) ? value.ToString("0.######", invariant) : string.Empty;

        private static string whole(int value) => value.ToString(invariant);

        /// <summary>Quoted when it has to be, and never a formula (a leading = + − @ is escaped with a quote mark).</summary>
        private static string text(string value)
        {
            if (value.Length > 0 && value[0] is '=' or '+' or '-' or '@' or '\t' or '\r')
                value = "'" + value;

            return value.AsSpan().IndexOfAny(",\"\r\n") >= 0 ? "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : value;
        }
    }
}
