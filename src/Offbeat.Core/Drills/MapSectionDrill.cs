using System;
using System.Linq;
using System.Text.Json.Serialization;

namespace Offbeat.Core.Drills
{
    /// <summary>
    /// A section of a real beatmap (usually a stream), as its notes' positions on the beat grid, played at
    /// <see cref="Bpm"/>: the map's own tempo, or slower or faster to practise it.
    /// </summary>
    /// <remarks>
    /// The notes are stored, not generated, so the drill is the same everywhere without the map: a run replays and
    /// re-scores from the spec alone, like every other drill.
    /// </remarks>
    public sealed record MapSectionDrill : DrillSpec
    {
        public const int MAX_TITLE_LENGTH = 160;

        /// <summary>Most beats from the first note to the last: about ten minutes at 400 BPM.</summary>
        public const int MAX_BEATS = 4096;

        /// <summary>The map and where in it, e.g. "Artist - Title [Insane] · 1:42".</summary>
        [JsonRequired]
        public string Title { get; init; } = string.Empty;

        /// <summary>The tempo it's played at.</summary>
        [JsonRequired]
        public double Bpm { get; init; } = 180;

        /// <summary>The map's own tempo there, to say how much slower or faster it's being played.</summary>
        [JsonRequired]
        public double SourceBpm { get; init; } = 180;

        /// <summary>
        /// Each note's position in <see cref="DrillSpec.TICKS_PER_BEAT"/>ths of a beat, rising, counted from the start of the
        /// first note's beat: the drill starts on a beat, like the map's clicks.
        /// </summary>
        [JsonRequired]
        public int[] Ticks { get; init; } = [];

        [JsonRequired]
        public TapStyle TapStyle { get; init; } = TapStyle.Any;

        /// <summary>How fast it's played against the map, e.g. 0.9.</summary>
        [JsonIgnore]
        public double Rate => SourceBpm > 0 ? Bpm / SourceBpm : 1;

        public override string Describe()
        {
            string rate = Math.Abs(Rate - 1) < 0.005 ? string.Empty : $" ({Math.Round(Rate * 100).ToString(System.Globalization.CultureInfo.InvariantCulture)}%)";
            return $"Map · {Title} · {FormatBpm(Bpm)} BPM{rate} · {Ticks.Length} notes{Style(TapStyle)}";
        }

        protected override void ValidateParameters()
        {
            // Read from JSON, "ticks": null gets through: refuse it like any bad value.
            if (Ticks is null || Title is null)
                throw new ArgumentException("A map section needs its title and notes.", nameof(Ticks));

            // Not a parameter out of range but nothing chosen yet: what the library's "Map" starts as.
            if (Ticks.Length == 0)
                throw new ArgumentException("Choose a map and one of its sections below.", nameof(Ticks));

            if (string.IsNullOrWhiteSpace(Title) || Title.Length > MAX_TITLE_LENGTH || Title.Any(char.IsControl))
                throw new ArgumentException($"The title must be 1 to {MAX_TITLE_LENGTH} ordinary characters.", nameof(Title));
            CheckBpm(Bpm, nameof(Bpm));
            CheckBpm(SourceBpm, nameof(SourceBpm), max: 1000);
            CheckDefined(TapStyle, nameof(TapStyle));
            CheckRange(Ticks.Length, 2, MAX_NOTES, nameof(Ticks));

            if (Ticks[0] < 0 || Ticks[0] >= TICKS_PER_BEAT)
                throw new ArgumentException("The first note must fall within the first beat.", nameof(Ticks));
            for (int i = 1; i < Ticks.Length; i++)
            {
                if (Ticks[i] <= Ticks[i - 1])
                    throw new ArgumentException("Notes must be in order, on different ticks.", nameof(Ticks));
            }

            if (Ticks[^1] > (long)MAX_BEATS * TICKS_PER_BEAT)
                throw new ArgumentException($"At most {MAX_BEATS} beats from first note to last.", nameof(Ticks));
        }

        protected override DrillChart Build(ChartBuilder builder, DrillRandom random)
        {
            for (int i = 0; i < Ticks.Length; i++)
                builder.Add(TickTime(Ticks[i], Bpm), KeyFor(TapStyle, i));
            return new DrillChart(this, builder.Notes);
        }

        // Records compare arrays by reference: compare the notes themselves, so the same section is the same drill.
        public bool Equals(MapSectionDrill? other) =>
            other is not null && base.Equals(other) && Title == other.Title && Bpm.Equals(other.Bpm) && SourceBpm.Equals(other.SourceBpm)
            && TapStyle == other.TapStyle && Ticks.AsSpan().SequenceEqual(other.Ticks);

        public override int GetHashCode() => HashCode.Combine(base.GetHashCode(), Title, Bpm, Ticks.Length);
    }
}
