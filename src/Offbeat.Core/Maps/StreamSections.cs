using System;
using System.Collections.Generic;
using System.Globalization;
using Offbeat.Core.Drills;

namespace Offbeat.Core.Maps
{
    /// <summary>A run of a map's notes at 1/4 or closer: a stream (or a long burst) worth practising on its own.</summary>
    /// <param name="StartMs">When its first note is, in the map.</param>
    /// <param name="Bpm">The map's tempo there.</param>
    /// <param name="Ticks">
    /// Each note's position in <see cref="DrillSpec.TICKS_PER_BEAT"/>ths of a beat, from the start of the beat the first
    /// note falls in (so the first is 0 on the beat, 12 a 1/4 after it…).
    /// </param>
    public sealed record StreamSection(double StartMs, double Bpm, IReadOnlyList<int> Ticks)
    {
        public int Notes => Ticks.Count;

        /// <summary>"1:42 · 32 notes · 200 BPM".</summary>
        public string Describe()
        {
            var at = TimeSpan.FromMilliseconds(Math.Max(0, StartMs));
            return $"{(int)at.TotalMinutes}:{at.Seconds.ToString("00", CultureInfo.InvariantCulture)} · {Notes.ToString(CultureInfo.InvariantCulture)} notes · "
                   + $"{Bpm.ToString("0.#", CultureInfo.InvariantCulture)} BPM";
        }

        /// <summary>The section as a drill, at <paramref name="bpm"/> (its own tempo if null).</summary>
        public MapSectionDrill ToDrill(string title, double? bpm = null) => new MapSectionDrill
        {
            Title = title,
            SourceBpm = Math.Round(Bpm, 2),
            Bpm = Math.Round(bpm ?? Bpm, 2),
            Ticks = [.. Ticks],
        };
    }

    /// <summary>Finds a map's streams.</summary>
    public static class StreamSections
    {
        /// <summary>Fewest notes for a section: two beats of 1/4, shorter than that is a burst, not a stream to practise.</summary>
        public const int MIN_NOTES = 9;

        /// <summary>A gap counts as 1/4 or closer within this much of a 1/4 beat: maps aren't always perfectly snapped.</summary>
        private const double slack = 1.1;

        /// <summary>The map's stream sections, in map order. Each sits within one tempo.</summary>
        public static IReadOnlyList<StreamSection> Find(OsuBeatmap map, int minNotes = MIN_NOTES)
        {
            ArgumentNullException.ThrowIfNull(map);

            var sections = new List<StreamSection>();
            var taps = map.TapTimesMs;
            int start = 0;

            for (int i = 1; i <= taps.Count; i++)
            {
                bool continues = i < taps.Count && inStream(map, taps[i - 1], taps[i]);
                if (continues)
                    continue;

                if (i - start >= minNotes)
                    sections.Add(section(map, taps, start, i));
                start = i;
            }

            return sections;
        }

        /// <summary>The longest section, and the fastest of the longest: the one most worth practising.</summary>
        public static StreamSection? Hardest(IReadOnlyList<StreamSection> sections)
        {
            ArgumentNullException.ThrowIfNull(sections);
            StreamSection? best = null;
            foreach (var s in sections)
            {
                if (best == null || s.Notes * s.Bpm > best.Notes * best.Bpm)
                    best = s;
            }

            return best;
        }

        private static bool inStream(OsuBeatmap map, double previous, double next)
        {
            var timing = map.TimingAt(previous);

            // A tempo change ends a section; a red line re-placed at the same tempo doesn't.
            if (Math.Abs(map.TimingAt(next).BeatLengthMs - timing.BeatLengthMs) > 1e-6)
                return false;

            double gap = next - previous;
            return gap > 0 && gap <= timing.BeatLengthMs / 4 * slack;
        }

        private static StreamSection section(OsuBeatmap map, IReadOnlyList<double> taps, int from, int to)
        {
            var timing = map.TimingAt(taps[from]);

            // A drill's tempo is 60 to 400 BPM: a map timed at half or double (a 42.5 BPM red line carrying 1/8 notes)
            // is the same rhythm at a doubled or halved tempo, on a grid of half or twice the beats.
            double beatLength = timing.BeatLengthMs;
            while (60_000 / beatLength < DrillSpec.MIN_BPM)
                beatLength /= 2;
            while (60_000 / beatLength > DrillSpec.MAX_BPM)
                beatLength *= 2;

            double ticksPerMs = DrillSpec.TICKS_PER_BEAT / beatLength;

            // Where in its beat the first note falls, so the metronome's clicks land on the map's beats, not on the
            // first note of a stream that starts on an off-beat.
            double sinceLine = (taps[from] - timing.TimeMs) * ticksPerMs;
            int phase = (int)(((long)Math.Round(sinceLine, MidpointRounding.AwayFromZero) % DrillSpec.TICKS_PER_BEAT + DrillSpec.TICKS_PER_BEAT) % DrillSpec.TICKS_PER_BEAT);

            var ticks = new List<int>(to - from);
            foreach (double time in slice(taps, from, to))
            {
                int tick = phase + (int)Math.Round((time - taps[from]) * ticksPerMs, MidpointRounding.AwayFromZero);

                // An unusual snap can round two notes onto one tick: keep them apart.
                if (ticks.Count > 0 && tick <= ticks[^1])
                    tick = ticks[^1] + 1;
                ticks.Add(tick);
            }

            return new StreamSection(taps[from], 60_000 / beatLength, ticks);
        }

        private static IEnumerable<double> slice(IReadOnlyList<double> list, int from, int to)
        {
            for (int i = from; i < to; i++)
                yield return list[i];
        }
    }
}
