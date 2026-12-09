using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace Offbeat.Core.Maps
{
    /// <summary>A tempo change (an uninherited timing point): from <see cref="TimeMs"/>, each beat lasts <see cref="BeatLengthMs"/>.</summary>
    public readonly record struct TimingPoint(double TimeMs, double BeatLengthMs)
    {
        public double Bpm => 60_000 / BeatLengthMs;
    }

    /// <summary>
    /// What Offbeat needs from an osu! beatmap (.osu): its names, tempo changes and when each object is tapped. Only
    /// osu!standard and osu!taiko maps, the modes where every object is a tap.
    /// </summary>
    public sealed class OsuBeatmap
    {
        /// <summary>Longest .osu text read: real maps are well under this; anything bigger isn't one.</summary>
        public const int MAX_LENGTH = 8 * 1024 * 1024;

        private OsuBeatmap(string artist, string title, string version, string creator, int mode, IReadOnlyList<TimingPoint> timing, IReadOnlyList<double> taps)
        {
            Artist = artist;
            Title = title;
            Version = version;
            Creator = creator;
            Mode = mode;
            TimingPoints = timing;
            TapTimesMs = taps;
        }

        public string Artist { get; }

        public string Title { get; }

        /// <summary>The difficulty's name, e.g. "Insane".</summary>
        public string Version { get; }

        public string Creator { get; }

        /// <summary>0 osu!standard, 1 osu!taiko.</summary>
        public int Mode { get; }

        /// <summary>Tempo changes, in time order (at least one).</summary>
        public IReadOnlyList<TimingPoint> TimingPoints { get; }

        /// <summary>When each object starts (circles, slider heads, taiko notes; never spinners), in time order.</summary>
        public IReadOnlyList<double> TapTimesMs { get; }

        /// <summary>"Artist - Title [Version]", as osu! names a difficulty.</summary>
        public string Name => $"{Artist} - {Title} [{Version}]";

        /// <summary>The tempo in force at <paramref name="timeMs"/> (the first one's before it starts).</summary>
        public TimingPoint TimingAt(double timeMs)
        {
            var current = TimingPoints[0];
            foreach (var point in TimingPoints)
            {
                if (point.TimeMs > timeMs)
                    break;
                current = point;
            }

            return current;
        }

        /// <summary>Reads a beatmap.</summary>
        /// <exception cref="FormatException">It isn't an osu!standard or osu!taiko beatmap Offbeat can use; the message says why.</exception>
        public static OsuBeatmap Parse(string text)
        {
            ArgumentNullException.ThrowIfNull(text);
            if (text.Length > MAX_LENGTH)
                throw new FormatException("That file is too big to be a beatmap.");

            using var reader = new StringReader(text);
            string? first = reader.ReadLine()?.TrimStart('﻿').Trim();
            if (first == null || !first.StartsWith("osu file format v", StringComparison.Ordinal))
                throw new FormatException("That isn't an osu! beatmap (.osu) file.");

            string section = string.Empty;
            var values = new Dictionary<string, string>(StringComparer.Ordinal);
            var timing = new List<TimingPoint>();
            var taps = new List<double>();

            for (string? line = reader.ReadLine(); line != null; line = reader.ReadLine())
            {
                line = line.Trim();
                if (line.Length == 0 || line.StartsWith("//", StringComparison.Ordinal))
                    continue;

                if (line[0] == '[' && line[^1] == ']')
                {
                    section = line[1..^1];
                    continue;
                }

                switch (section)
                {
                    case "General":
                    case "Metadata":
                        int colon = line.IndexOf(':', StringComparison.Ordinal);
                        if (colon > 0)
                            values[line[..colon].Trim()] = line[(colon + 1)..].Trim();
                        break;

                    case "TimingPoints":
                        if (readTimingPoint(line) is TimingPoint point)
                            timing.Add(point);
                        break;

                    case "HitObjects":
                        if (readTap(line) is double time)
                            taps.Add(time);
                        break;
                }
            }

            int mode = values.TryGetValue("Mode", out string? m) && int.TryParse(m, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) ? parsed : 0;
            if (mode is not (0 or 1))
                throw new FormatException("Only osu!standard and osu!taiko maps can be practised: catch and mania maps aren't all taps.");
            if (timing.Count == 0)
                throw new FormatException("That beatmap has no timing.");
            if (taps.Count == 0)
                throw new FormatException("That beatmap has no notes.");

            timing.Sort((a, b) => a.TimeMs.CompareTo(b.TimeMs));
            taps.Sort();

            return new OsuBeatmap(
                values.GetValueOrDefault("Artist", "Unknown artist"),
                values.GetValueOrDefault("Title", "Untitled"),
                values.GetValueOrDefault("Version", "Unnamed"),
                values.GetValueOrDefault("Creator", string.Empty),
                mode, timing, taps);
        }

        /// <summary>time,beatLength,meter,sampleSet,sampleIndex,volume,uninherited,effects: only uninherited points (tempo).</summary>
        private static TimingPoint? readTimingPoint(string line)
        {
            string[] parts = line.Split(',');
            if (parts.Length < 2 || !tryNumber(parts[0], out double time) || !tryNumber(parts[1], out double beatLength))
                return null;

            // Old formats have no "uninherited" field: there, a positive beat length is a tempo.
            bool uninherited = parts.Length > 6 ? parts[6].Trim() == "1" : beatLength > 0;
            if (!uninherited || !double.IsFinite(beatLength) || beatLength <= 0)
                return null;

            return new TimingPoint(time, beatLength);
        }

        /// <summary>x,y,time,type,…: the time, unless it's a spinner (bit 3) or a mania hold (bit 7).</summary>
        private static double? readTap(string line)
        {
            string[] parts = line.Split(',');
            if (parts.Length < 4 || !tryNumber(parts[2], out double time)
                                 || !int.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out int type))
                return null;

            return (type & (8 | 128)) != 0 ? null : time;
        }

        private static bool tryNumber(string text, out double value) =>
            double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value);
    }
}
