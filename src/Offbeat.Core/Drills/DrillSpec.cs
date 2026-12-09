using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json.Serialization;

namespace Offbeat.Core.Drills
{
    /// <summary>How a stream-like drill is meant to be tapped.</summary>
    public enum TapStyle
    {
        /// <summary>Any key, any order.</summary>
        Any,

        /// <summary>Alternating between two keys, starting on the first.</summary>
        Alternate,

        /// <summary>One key only.</summary>
        SingleTap,
    }

    /// <summary>
    /// A drill defined as data: its type, parameters and seed. The same spec always generates the same notes
    /// (<see cref="Generate"/>), so a run can be replayed and re-scored from the spec alone, here or on the server.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <see cref="Version"/> is the generator version the spec was made for. Generators never change what an existing
    /// version produces: a change that would is a new version, and the old one stays to regenerate old specs.
    /// </para>
    /// <para>
    /// Times are worked out with integer ticks and IEEE basic arithmetic only (no logarithms or powers, whose last bits can
    /// differ between platforms), rounded to whole nanoseconds, so every machine gets exactly the same chart.
    /// </para>
    /// </remarks>
    [JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
    [JsonDerivedType(typeof(StreamDrill), "stream")]
    [JsonDerivedType(typeof(BurstDrill), "burst")]
    [JsonDerivedType(typeof(DeathstreamDrill), "deathstream")]
    [JsonDerivedType(typeof(SpeedTestDrill), "speed-test")]
    [JsonDerivedType(typeof(SingleTapDrill), "single-tap")]
    [JsonDerivedType(typeof(AlternateCheckDrill), "alternate-check")]
    [JsonDerivedType(typeof(RhythmDrill), "rhythm")]
    [JsonDerivedType(typeof(GallopDrill), "gallop")]
    [JsonDerivedType(typeof(BpmLadderDrill), "bpm-ladder")]
    [JsonDerivedType(typeof(MapSectionDrill), "map-section")]
    public abstract record DrillSpec
    {
        /// <summary>The newest generator version: what new specs are made with.</summary>
        public const int CURRENT_VERSION = 1;

        public const double MIN_BPM = 60;
        public const double MAX_BPM = 400;
        public const int MAX_NOTES = 4096;

        /// <summary>Ticks per beat: divisible by 2, 3, 4, 6, 8, 12 and 16, so every common snap is a whole number of ticks.</summary>
        public const int TICKS_PER_BEAT = 48;

        /// <summary>Ticks in a 1/4 note.</summary>
        public const int QUARTER = TICKS_PER_BEAT / 4;

        /// <summary>The generator version this spec is for. Every parameter is required in JSON (missing ones would otherwise be zero, not the defaults here), so a stored spec says exactly what it means.</summary>
        [JsonRequired]
        public int Version { get; init; } = CURRENT_VERSION;

        /// <summary>The seed for anything random in the drill. Drills with nothing random ignore it.</summary>
        [JsonRequired]
        public ulong Seed { get; init; }

        /// <summary>A short description for lists and leaderboards, e.g. "Stream · 200 BPM · 256 notes".</summary>
        public abstract string Describe();

        /// <summary>Checks the parameters.</summary>
        /// <exception cref="ArgumentException">One is out of range; the message says which and why.</exception>
        public void Validate()
        {
            if (Version is < 1 or > CURRENT_VERSION)
                throw new ArgumentException($"Unknown drill version {Version}: this build generates versions 1 to {CURRENT_VERSION}.", nameof(Version));

            ValidateParameters();
        }

        /// <summary>Generates the chart.</summary>
        /// <exception cref="ArgumentException">The spec isn't valid (see <see cref="Validate"/>).</exception>
        public DrillChart Generate()
        {
            Validate();
            var builder = new ChartBuilder();
            return Build(builder, new DrillRandom(Seed));
        }

        protected abstract void ValidateParameters();

        protected abstract DrillChart Build(ChartBuilder builder, DrillRandom random);

        /// <summary>When tick <paramref name="tick"/> falls at a constant <paramref name="bpm"/>, in whole nanoseconds.</summary>
        protected static long TickTime(long tick, double bpm) => (long)Math.Round(tick * (60e9 / TICKS_PER_BEAT) / bpm, MidpointRounding.AwayFromZero);

        /// <summary>The key for the <paramref name="i"/>th note of a group tapped in <paramref name="style"/>.</summary>
        protected static KeyRole KeyFor(TapStyle style, int i) => style switch
        {
            TapStyle.Alternate => i % 2 == 0 ? KeyRole.Primary : KeyRole.Secondary,
            TapStyle.SingleTap => KeyRole.Primary,
            _ => KeyRole.Any,
        };

        protected static void CheckBpm(double bpm, string name, double max = MAX_BPM)
        {
            if (!double.IsFinite(bpm) || bpm < MIN_BPM || bpm > max)
                throw new ArgumentException($"{name} must be between {MIN_BPM} and {max} BPM.", name);
        }

        protected static void CheckRange(int value, int min, int max, string name)
        {
            if (value < min || value > max)
                throw new ArgumentException($"{name} must be between {min} and {max}.", name);
        }

        protected static void CheckDefined<T>(T value, string name)
            where T : struct, Enum
        {
            if (!Enum.IsDefined(value))
                throw new ArgumentException($"{name} isn't a known value.", name);
        }

        protected static string FormatBpm(double bpm) => bpm.ToString("0.##", CultureInfo.InvariantCulture);

        protected static string Style(TapStyle style) => style switch
        {
            TapStyle.Alternate => " · alternate",
            TapStyle.SingleTap => " · single-tap",
            _ => string.Empty,
        };

        /// <summary>Collects notes, checking they only ever move forward in time.</summary>
        protected sealed class ChartBuilder
        {
            private readonly List<DrillNote> notes = new List<DrillNote>();

            public int Count => notes.Count;

            public void Add(long timeNanos, KeyRole key)
            {
                // Validation should already stop this; a generator that gets past it is a bug, caught here.
                if (notes.Count >= MAX_NOTES)
                    throw new InvalidOperationException($"A chart can have at most {MAX_NOTES} notes.");

                if (notes.Count > 0 && timeNanos <= notes[^1].TimeNanos)
                    throw new InvalidOperationException("Notes must be in strictly increasing time order.");

                notes.Add(new DrillNote(notes.Count, timeNanos, key));
            }

            public IReadOnlyList<DrillNote> Notes => notes;
        }
    }
}
