using System;
using System.Globalization;
using System.Text.Json.Serialization;

namespace Offbeat.Core.Drills
{
    /// <summary>Continuous 1/4 notes at a constant tempo.</summary>
    public sealed record StreamDrill : DrillSpec
    {
        [JsonRequired]
        public double Bpm { get; init; } = 180;
        [JsonRequired]
        public int Notes { get; init; } = 128;
        [JsonRequired]
        public TapStyle TapStyle { get; init; } = TapStyle.Alternate;

        public override string Describe() => $"Stream · {FormatBpm(Bpm)} BPM · {Notes} notes{Style(TapStyle)}";

        protected override void ValidateParameters()
        {
            CheckBpm(Bpm, nameof(Bpm));
            CheckRange(Notes, 2, MAX_NOTES, nameof(Notes));
            CheckDefined(TapStyle, nameof(TapStyle));
        }

        protected override DrillChart Build(ChartBuilder builder, DrillRandom random)
        {
            for (int i = 0; i < Notes; i++)
                builder.Add(TickTime((long)i * QUARTER, Bpm), KeyFor(TapStyle, i));
            return new DrillChart(this, builder.Notes);
        }
    }

    /// <summary>Groups of 1/4 notes separated by rests.</summary>
    public sealed record BurstDrill : DrillSpec
    {
        [JsonRequired]
        public double Bpm { get; init; } = 180;

        /// <summary>Notes per burst.</summary>
        [JsonRequired]
        public int BurstSize { get; init; } = 5;

        /// <summary>Up to this many notes more or fewer per burst, chosen from the seed. 0 for every burst the same size.</summary>
        [JsonRequired]
        public int SizeVariation { get; init; }

        /// <summary>1/4-note rests between bursts.</summary>
        [JsonRequired]
        public int GapQuarters { get; init; } = 3;

        /// <summary>How many bursts.</summary>
        [JsonRequired]
        public int Bursts { get; init; } = 32;

        /// <summary>Alternating bursts each start on the first key, as most players play them.</summary>
        [JsonRequired]
        public TapStyle TapStyle { get; init; } = TapStyle.Alternate;

        public override string Describe() => $"Burst · {FormatBpm(Bpm)} BPM · {Bursts} × {BurstSize}"
                                             + (SizeVariation > 0 ? $"±{SizeVariation.ToString(CultureInfo.InvariantCulture)}" : string.Empty)
                                             + Style(TapStyle);

        protected override void ValidateParameters()
        {
            CheckBpm(Bpm, nameof(Bpm));
            CheckRange(BurstSize, 3, 15, nameof(BurstSize));
            CheckRange(SizeVariation, 0, BurstSize - 2, nameof(SizeVariation));
            CheckRange(GapQuarters, 1, 16, nameof(GapQuarters));
            CheckRange(Bursts, 1, 512, nameof(Bursts));
            CheckDefined(TapStyle, nameof(TapStyle));

            if ((long)Bursts * (BurstSize + SizeVariation) > MAX_NOTES)
                throw new ArgumentException($"At most {MAX_NOTES} notes in all.", nameof(Bursts));
        }

        protected override DrillChart Build(ChartBuilder builder, DrillRandom random)
        {
            long tick = 0;

            for (int b = 0; b < Bursts; b++)
            {
                int size = SizeVariation == 0 ? BurstSize : random.NextInt(BurstSize - SizeVariation, BurstSize + SizeVariation);

                for (int i = 0; i < size; i++, tick += QUARTER)
                    builder.Add(TickTime(tick, Bpm), KeyFor(TapStyle, i));

                tick += (long)GapQuarters * QUARTER;
            }

            return new DrillChart(this, builder.Notes);
        }
    }

    /// <summary>A long stream for stamina, its tempo moving steadily from <see cref="StartBpm"/> to <see cref="EndBpm"/>.</summary>
    public sealed record DeathstreamDrill : DrillSpec
    {
        [JsonRequired]
        public double StartBpm { get; init; } = 170;
        [JsonRequired]
        public double EndBpm { get; init; } = 190;
        [JsonRequired]
        public int Seconds { get; init; } = 60;
        [JsonRequired]
        public TapStyle TapStyle { get; init; } = TapStyle.Alternate;

        public override string Describe() => StartBpm == EndBpm
            ? $"Deathstream · {FormatBpm(StartBpm)} BPM · {Seconds} s{Style(TapStyle)}"
            : $"Deathstream · {FormatBpm(StartBpm)}→{FormatBpm(EndBpm)} BPM · {Seconds} s{Style(TapStyle)}";

        protected override void ValidateParameters()
        {
            CheckBpm(StartBpm, nameof(StartBpm));
            CheckBpm(EndBpm, nameof(EndBpm));
            CheckRange(Seconds, 5, 600, nameof(Seconds));
            CheckDefined(TapStyle, nameof(TapStyle));

            // Every gap is at least the (rounded) gap at the fastest tempo, and the end is inclusive: at most
            // duration / that gap + 1 notes. The same rounding as the generator, so the bound is exact for a steady tempo.
            long shortestGap = TickTime(QUARTER, Math.Max(StartBpm, EndBpm));
            if (Seconds * 1_000_000_000L / shortestGap + 1 > MAX_NOTES)
                throw new ArgumentException($"At most {MAX_NOTES} notes: shorten it or slow it down.", nameof(Seconds));
        }

        protected override DrillChart Build(ChartBuilder builder, DrillRandom random)
        {
            // Each 1/4 note's gap uses the tempo at that note, which moves linearly with time.
            long duration = Seconds * 1_000_000_000L;
            long time = 0;

            for (int i = 0; time <= duration; i++)
            {
                builder.Add(time, KeyFor(TapStyle, i));

                double bpm = StartBpm + (EndBpm - StartBpm) * ((double)time / duration);
                time += TickTime(QUARTER, bpm);
            }

            return new DrillChart(this, builder.Notes);
        }
    }

    /// <summary>Tap as fast as possible, for a time or a number of taps. No notes.</summary>
    public sealed record SpeedTestDrill : DrillSpec
    {
        /// <summary>How long, if timed. Exactly one of this and <see cref="Taps"/> is set (in JSON both are present, one null).</summary>
        [JsonRequired]
        public int? Seconds { get; init; }

        /// <summary>How many taps, if counted.</summary>
        [JsonRequired]
        public int? Taps { get; init; }

        public override string Describe() => Seconds is int s
            ? $"Speed test · {s.ToString(CultureInfo.InvariantCulture)} s"
            : $"Speed test · {Taps.GetValueOrDefault().ToString(CultureInfo.InvariantCulture)} taps";

        protected override void ValidateParameters()
        {
            if (Seconds.HasValue == Taps.HasValue)
                throw new ArgumentException("A speed test is either timed or counted: set exactly one of Seconds and Taps.", nameof(Seconds));

            if (Seconds is int s)
                CheckRange(s, 1, 120, nameof(Seconds));
            if (Taps is int t)
                CheckRange(t, 1, 2000, nameof(Taps));
        }

        protected override DrillChart Build(ChartBuilder builder, DrillRandom random) =>
            new DrillChart(this, builder.Notes, Seconds * 1_000_000_000L, Taps);
    }

    /// <summary>The note value of a single-tap drill.</summary>
    public enum SingleTapSnap
    {
        Half,
        Quarter,
    }

    /// <summary>Single-tapping: one key, 1/2 or 1/4 notes.</summary>
    public sealed record SingleTapDrill : DrillSpec
    {
        [JsonRequired]
        public double Bpm { get; init; } = 160;
        [JsonRequired]
        public SingleTapSnap Snap { get; init; } = SingleTapSnap.Half;
        [JsonRequired]
        public int Notes { get; init; } = 128;

        public override string Describe() => $"Single-tap · {FormatBpm(Bpm)} BPM · 1/{(Snap == SingleTapSnap.Half ? 2 : 4)} · {Notes} notes";

        protected override void ValidateParameters()
        {
            CheckBpm(Bpm, nameof(Bpm));
            CheckDefined(Snap, nameof(Snap));
            CheckRange(Notes, 2, MAX_NOTES, nameof(Notes));
        }

        protected override DrillChart Build(ChartBuilder builder, DrillRandom random)
        {
            int step = Snap == SingleTapSnap.Half ? 2 * QUARTER : QUARTER;
            for (int i = 0; i < Notes; i++)
                builder.Add(TickTime((long)i * step, Bpm), KeyRole.Primary);
            return new DrillChart(this, builder.Notes);
        }
    }

    /// <summary>A stream that checks alternation: every note expects the other key from the one before.</summary>
    public sealed record AlternateCheckDrill : DrillSpec
    {
        [JsonRequired]
        public double Bpm { get; init; } = 160;
        [JsonRequired]
        public int Notes { get; init; } = 128;

        /// <summary>Strict: a wrong-key tap breaks combo. Lenient: it's only counted.</summary>
        [JsonRequired]
        public bool Strict { get; init; } = true;

        public override string Describe() => $"Alternate check · {FormatBpm(Bpm)} BPM · {Notes} notes · {(Strict ? "strict" : "lenient")}";

        protected override void ValidateParameters()
        {
            CheckBpm(Bpm, nameof(Bpm));
            CheckRange(Notes, 2, MAX_NOTES, nameof(Notes));
        }

        protected override DrillChart Build(ChartBuilder builder, DrillRandom random)
        {
            for (int i = 0; i < Notes; i++)
                builder.Add(TickTime((long)i * QUARTER, Bpm), KeyFor(TapStyle.Alternate, i));
            return new DrillChart(this, builder.Notes);
        }
    }

    /// <summary>The note values a rhythm drill may mix. Each beat is filled with one of them, or rests.</summary>
    [Flags]
    public enum RhythmSnaps
    {
        None = 0,
        Half = 1,
        Third = 2,
        Quarter = 4,
        Sixth = 8,

        /// <summary>A beat of silence (never the first, and never two in a row).</summary>
        Rest = 16,
    }

    /// <summary>Mixed snaps: each beat is a random choice of 1/2, 1/3, 1/4, 1/6 or a rest, from the seed.</summary>
    public sealed record RhythmDrill : DrillSpec
    {
        [JsonRequired]
        public double Bpm { get; init; } = 150;
        [JsonRequired]
        public RhythmSnaps Snaps { get; init; } = RhythmSnaps.Half | RhythmSnaps.Third | RhythmSnaps.Quarter;
        [JsonRequired]
        public int Beats { get; init; } = 64;

        private static readonly (RhythmSnaps Snap, int Divisions)[] all =
        {
            (RhythmSnaps.Half, 2),
            (RhythmSnaps.Third, 3),
            (RhythmSnaps.Quarter, 4),
            (RhythmSnaps.Sixth, 6),
            (RhythmSnaps.Rest, 0),
        };

        public override string Describe() => $"Rhythm · {FormatBpm(Bpm)} BPM · {Beats} beats · {describeSnaps()}";

        protected override void ValidateParameters()
        {
            CheckBpm(Bpm, nameof(Bpm), max: 300);
            CheckRange(Beats, 4, 1024, nameof(Beats));

            const RhythmSnaps known = RhythmSnaps.Half | RhythmSnaps.Third | RhythmSnaps.Quarter | RhythmSnaps.Sixth | RhythmSnaps.Rest;
            if ((Snaps & ~known) != 0)
                throw new ArgumentException("Unknown snap.", nameof(Snaps));
            if ((Snaps & ~RhythmSnaps.Rest) == 0)
                throw new ArgumentException("Choose at least one note value.", nameof(Snaps));
            if ((long)Beats * maxDivisions() + 1 > MAX_NOTES) // + the closing downbeat
                throw new ArgumentException($"At most {MAX_NOTES} notes: use fewer beats.", nameof(Beats));
        }

        protected override DrillChart Build(ChartBuilder builder, DrillRandom random)
        {
            var notes = Array.FindAll(all, s => s.Snap != RhythmSnaps.Rest && (Snaps & s.Snap) != 0);
            var withRest = (Snaps & RhythmSnaps.Rest) != 0 ? [.. notes, all[^1]] : notes;
            bool rested = true; // so the first beat isn't a rest

            for (int beat = 0; beat < Beats; beat++)
            {
                var choices = rested ? notes : withRest;
                var (_, divisions) = choices[random.NextInt(choices.Length)];
                rested = divisions == 0;

                for (int d = 0; d < divisions; d++)
                    builder.Add(TickTime((long)beat * TICKS_PER_BEAT + d * (TICKS_PER_BEAT / divisions), Bpm), KeyRole.Any);
            }

            // A final note on the downbeat after the last beat, so the drill ends on a beat rather than mid-pattern.
            builder.Add(TickTime((long)Beats * TICKS_PER_BEAT, Bpm), KeyRole.Any);
            return new DrillChart(this, builder.Notes);
        }

        private int maxDivisions()
        {
            int max = 0;
            foreach (var (snap, divisions) in all)
            {
                if ((Snaps & snap) != 0)
                    max = Math.Max(max, divisions);
            }

            return max;
        }

        private string describeSnaps()
        {
            var parts = new System.Collections.Generic.List<string>();
            foreach (var (snap, divisions) in all)
            {
                if ((Snaps & snap) != 0)
                    parts.Add(divisions == 0 ? "rests" : $"1/{divisions.ToString(CultureInfo.InvariantCulture)}");
            }

            return string.Join(", ", parts);
        }
    }

    /// <summary>A common osu! rhythm, repeated.</summary>
    public enum GallopPattern
    {
        /// <summary>Two 1/4 notes, then a 1/2 rest: x x . .</summary>
        Gallop,

        /// <summary>Three 1/4 notes, then a 1/4 rest: x x x .</summary>
        Triple,

        /// <summary>A 1/4 stream cut by a single 1/4 rest every 3 to 7 notes, where from the seed.</summary>
        CutStream,
    }

    /// <summary>Gallops, triples and cut streams.</summary>
    public sealed record GallopDrill : DrillSpec
    {
        [JsonRequired]
        public double Bpm { get; init; } = 180;
        [JsonRequired]
        public GallopPattern Pattern { get; init; } = GallopPattern.Gallop;
        [JsonRequired]
        public int Beats { get; init; } = 64;

        public override string Describe() => $"{Pattern switch
        {
            GallopPattern.Gallop => "Gallop",
            GallopPattern.Triple => "Triples",
            _ => "Cut stream",
        }} · {FormatBpm(Bpm)} BPM · {Beats} beats";

        protected override void ValidateParameters()
        {
            CheckBpm(Bpm, nameof(Bpm));
            CheckDefined(Pattern, nameof(Pattern));
            CheckRange(Beats, 4, MAX_NOTES / 4, nameof(Beats));
        }

        protected override DrillChart Build(ChartBuilder builder, DrillRandom random)
        {
            long end = (long)Beats * TICKS_PER_BEAT;

            if (Pattern == GallopPattern.CutStream)
            {
                long tick = 0;
                while (tick <= end)
                {
                    int run = random.NextInt(3, 7);
                    for (int i = 0; i < run && tick <= end; i++, tick += QUARTER)
                        builder.Add(TickTime(tick, Bpm), KeyRole.Any);
                    tick += QUARTER;
                }
            }
            else
            {
                int perBeat = Pattern == GallopPattern.Gallop ? 2 : 3;
                for (long beat = 0; beat < Beats; beat++)
                {
                    for (int i = 0; i < perBeat; i++)
                        builder.Add(TickTime(beat * TICKS_PER_BEAT + i * QUARTER, Bpm), KeyRole.Any);
                }

                builder.Add(TickTime(end, Bpm), KeyRole.Any);
            }

            return new DrillChart(this, builder.Notes);
        }
    }

    /// <summary>
    /// Streams that get faster each set while the player's unstable rate stays under <see cref="MaxUnstableRate"/>. The
    /// runner decides whether there's a next set; each set is generated with <see cref="GenerateSet"/>.
    /// </summary>
    /// <remarks>
    /// Unlike the other drills, which notes were played depends on the player, so the spec alone can't regenerate a run:
    /// a recorded run must also say how many sets were played and where each started.
    /// </remarks>
    public sealed record BpmLadderDrill : DrillSpec
    {
        [JsonRequired]
        public double StartBpm { get; init; } = 150;
        [JsonRequired]
        public double StepBpm { get; init; } = 10;
        [JsonRequired]
        public int NotesPerSet { get; init; } = 64;
        [JsonRequired]
        public double MaxUnstableRate { get; init; } = 150;
        [JsonRequired]
        public int MaxSets { get; init; } = 10;
        [JsonRequired]
        public TapStyle TapStyle { get; init; } = TapStyle.Alternate;

        public override string Describe() =>
            $"BPM ladder · from {FormatBpm(StartBpm)} BPM · +{FormatBpm(StepBpm)} per set · UR under {MaxUnstableRate.ToString("0", CultureInfo.InvariantCulture)}{Style(TapStyle)}";

        /// <summary>The tempo of set <paramref name="set"/> (from 0).</summary>
        public double SetBpm(int set) => StartBpm + StepBpm * set;

        /// <summary>Generates set <paramref name="set"/> (from 0): a stream at <see cref="SetBpm"/>.</summary>
        public DrillChart GenerateSet(int set)
        {
            Validate();
            if (set < 0 || set >= MaxSets)
                throw new ArgumentOutOfRangeException(nameof(set), set, $"Sets run from 0 to {MaxSets - 1}.");

            var stream = new StreamDrill { Version = Version, Seed = Seed, Bpm = SetBpm(set), Notes = NotesPerSet, TapStyle = TapStyle };
            return new DrillChart(this, stream.Generate().Notes);
        }

        protected override void ValidateParameters()
        {
            CheckBpm(StartBpm, nameof(StartBpm));
            if (!double.IsFinite(StepBpm) || StepBpm < 1 || StepBpm > 50)
                throw new ArgumentException("StepBpm must be between 1 and 50.", nameof(StepBpm));
            CheckRange(NotesPerSet, 8, 512, nameof(NotesPerSet));
            if (!double.IsFinite(MaxUnstableRate) || MaxUnstableRate < 30 || MaxUnstableRate > 500)
                throw new ArgumentException("MaxUnstableRate must be between 30 and 500.", nameof(MaxUnstableRate));
            CheckRange(MaxSets, 1, 50, nameof(MaxSets));
            CheckDefined(TapStyle, nameof(TapStyle));
            if (SetBpm(MaxSets - 1) > MAX_BPM)
                throw new ArgumentException($"The last set would be over {MAX_BPM} BPM: fewer sets or a smaller step.", nameof(MaxSets));
        }

        /// <summary>The first set.</summary>
        protected override DrillChart Build(ChartBuilder builder, DrillRandom random) => GenerateSet(0);
    }
}
