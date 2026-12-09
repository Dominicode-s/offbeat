using System;
using System.Collections.Generic;
using Offbeat.Core.Drills;

namespace Offbeat.Game.Drills
{
    /// <summary>A setting of a drill the player can change.</summary>
    public abstract record DrillParameter(string Label)
    {
        /// <summary>Whether it applies to a spec (e.g. a speed test's seconds only when it's timed). Always, if null.</summary>
        public Func<DrillSpec, bool>? Shown { get; init; }
    }

    /// <summary>A number, stepped up and down.</summary>
    /// <param name="Label">What it's called.</param>
    /// <param name="Min">The lowest it goes.</param>
    /// <param name="Max">The highest it goes (the spec may refuse less, e.g. a combination too long).</param>
    /// <param name="Step">How far one click moves it.</param>
    /// <param name="Unit">Shown after the value, e.g. "BPM".</param>
    /// <param name="Get">Reads it from a spec.</param>
    /// <param name="Set">A spec with it changed.</param>
    public sealed record NumberParameter(string Label, double Min, double Max, double Step, string Unit, Func<DrillSpec, double> Get, Func<DrillSpec, double, DrillSpec> Set)
        : DrillParameter(Label);

    /// <summary>One of a few options.</summary>
    /// <param name="Label">What it's called.</param>
    /// <param name="Options">The values and what to call them.</param>
    /// <param name="Get">Reads it from a spec.</param>
    /// <param name="Set">A spec with it changed.</param>
    public sealed record OptionParameter(string Label, IReadOnlyList<(int Value, string Label)> Options, Func<DrillSpec, int> Get, Func<DrillSpec, int, DrillSpec> Set)
        : DrillParameter(Label);

    /// <summary>A kind of drill: what it's for, its settings and some ready-made versions.</summary>
    public sealed record DrillType(string Name, string Explanation, DrillSpec Default, IReadOnlyList<DrillParameter> Parameters, IReadOnlyList<(string Name, DrillSpec Spec)> Presets)
    {
        /// <summary>
        /// Whether the drill comes from something the player chooses (a map), so <see cref="Default"/> is only a
        /// placeholder that can't be played until they do.
        /// </summary>
        public bool IsChosen { get; init; }
    }

    /// <summary>Every kind of drill Offbeat has, for the library.</summary>
    public static class DrillCatalogue
    {
        private static readonly (int, string)[] tap_styles = { ((int)TapStyle.Alternate, "Alternate"), ((int)TapStyle.SingleTap, "Single-tap"), ((int)TapStyle.Any, "Any") };

        private static NumberParameter bpm<T>(string label, Func<T, double> get, Func<T, double, T> set, double max = DrillSpec.MAX_BPM)
            where T : DrillSpec =>
            new NumberParameter(label, DrillSpec.MIN_BPM, max, 5, "BPM", s => get((T)s), (s, v) => set((T)s, v));

        private static NumberParameter number<T>(string label, double min, double max, double step, string unit, Func<T, double> get, Func<T, double, T> set)
            where T : DrillSpec =>
            new NumberParameter(label, min, max, step, unit, s => get((T)s), (s, v) => set((T)s, v));

        private static OptionParameter option<T>(string label, IReadOnlyList<(int, string)> options, Func<T, int> get, Func<T, int, T> set)
            where T : DrillSpec =>
            new OptionParameter(label, options, s => get((T)s), (s, v) => set((T)s, v));

        private static OptionParameter snap(string label, RhythmSnaps flag) =>
            option<RhythmDrill>(label, new[] { (1, "On"), (0, "Off") }, s => (s.Snaps & flag) != 0 ? 1 : 0,
                (s, v) => s with { Snaps = v == 1 ? s.Snaps | flag : s.Snaps & ~flag });

        public static readonly IReadOnlyList<DrillType> TYPES = new[]
        {
            new DrillType(
                "Stream",
                "Unbroken 1/4 notes at one tempo: the core of streaming.",
                new StreamDrill { Bpm = 180, Notes = 128 },
                new DrillParameter[]
                {
                    bpm<StreamDrill>("Tempo", s => s.Bpm, (s, v) => s with { Bpm = v }),
                    number<StreamDrill>("Notes", 16, DrillSpec.MAX_NOTES, 16, "notes", s => s.Notes, (s, v) => s with { Notes = (int)v }),
                    option<StreamDrill>("Tapping", tap_styles, s => (int)s.TapStyle, (s, v) => s with { TapStyle = (TapStyle)v }),
                },
                new (string, DrillSpec)[]
                {
                    ("Warm-up 160 × 64", new StreamDrill { Bpm = 160, Notes = 64 }),
                    ("180 × 128", new StreamDrill { Bpm = 180, Notes = 128 }),
                    ("200 × 256", new StreamDrill { Bpm = 200, Notes = 256 }),
                    ("230 × 32", new StreamDrill { Bpm = 230, Notes = 32 }),
                }),
            new DrillType(
                "Burst",
                "Short groups of 1/4 notes with rests between: starting and stopping cleanly.",
                new BurstDrill { Bpm = 200, BurstSize = 5, GapQuarters = 3, Bursts = 32 },
                new DrillParameter[]
                {
                    bpm<BurstDrill>("Tempo", s => s.Bpm, (s, v) => s with { Bpm = v }),
                    number<BurstDrill>("Burst size", 3, 15, 1, "notes", s => s.BurstSize, (s, v) => s with { BurstSize = (int)v, SizeVariation = Math.Min(s.SizeVariation, (int)v - 2) }),
                    number<BurstDrill>("Size varies by", 0, 13, 1, "notes", s => s.SizeVariation, (s, v) => s with { SizeVariation = (int)v }),
                    number<BurstDrill>("Rest between", 1, 16, 1, "× 1/4", s => s.GapQuarters, (s, v) => s with { GapQuarters = (int)v }),
                    number<BurstDrill>("Bursts", 4, 512, 4, "bursts", s => s.Bursts, (s, v) => s with { Bursts = (int)v }),
                    option<BurstDrill>("Tapping", tap_styles, s => (int)s.TapStyle, (s, v) => s with { TapStyle = (TapStyle)v }),
                },
                new (string, DrillSpec)[]
                {
                    ("Triples 200", new BurstDrill { Bpm = 200, BurstSize = 3, GapQuarters = 1, Bursts = 64 }),
                    ("5-note 200", new BurstDrill { Bpm = 200, BurstSize = 5, GapQuarters = 3, Bursts = 32 }),
                    ("Mixed 5–9 at 210", new BurstDrill { Bpm = 210, BurstSize = 7, SizeVariation = 2, GapQuarters = 3, Bursts = 32 }),
                }),
            new DrillType(
                "Deathstream",
                "A long stream for stamina, optionally speeding up as it goes.",
                new DeathstreamDrill { StartBpm = 170, EndBpm = 190, Seconds = 60 },
                new DrillParameter[]
                {
                    bpm<DeathstreamDrill>("Starting tempo", s => s.StartBpm, (s, v) => s with { StartBpm = v }),
                    bpm<DeathstreamDrill>("Ending tempo", s => s.EndBpm, (s, v) => s with { EndBpm = v }),
                    number<DeathstreamDrill>("Length", 5, 600, 5, "s", s => s.Seconds, (s, v) => s with { Seconds = (int)v }),
                    option<DeathstreamDrill>("Tapping", tap_styles, s => (int)s.TapStyle, (s, v) => s with { TapStyle = (TapStyle)v }),
                },
                new (string, DrillSpec)[]
                {
                    ("Steady 170 for 60 s", new DeathstreamDrill { StartBpm = 170, EndBpm = 170, Seconds = 60 }),
                    ("170 → 190, 60 s", new DeathstreamDrill { StartBpm = 170, EndBpm = 190, Seconds = 60 }),
                    ("180 for 3 minutes", new DeathstreamDrill { StartBpm = 180, EndBpm = 180, Seconds = 180 }),
                }),
            new DrillType(
                "Speed",
                "Tap as fast as you can: for a time, or a number of taps. Timed from your first tap.",
                new SpeedTestDrill { Seconds = 10 },
                new DrillParameter[]
                {
                    option<SpeedTestDrill>("Ends after", new[] { (0, "A time"), (1, "A number of taps") }, s => s.Taps != null ? 1 : 0,
                        (s, v) => v == 1 ? s with { Seconds = null, Taps = s.Taps ?? 100 } : s with { Seconds = s.Seconds ?? 10, Taps = null }),
                    number<SpeedTestDrill>("Length", 1, 120, 5, "s", s => s.Seconds ?? 10, (s, v) => s with { Seconds = (int)v, Taps = null })
                        with { Shown = s => ((SpeedTestDrill)s).Taps == null },
                    number<SpeedTestDrill>("Taps", 10, 2000, 10, "taps", s => s.Taps ?? 100, (s, v) => s with { Taps = (int)v, Seconds = null })
                        with { Shown = s => ((SpeedTestDrill)s).Taps != null },
                },
                new (string, DrillSpec)[]
                {
                    ("10 seconds", new SpeedTestDrill { Seconds = 10 }),
                    ("30 seconds", new SpeedTestDrill { Seconds = 30 }),
                    ("100 taps", new SpeedTestDrill { Taps = 100 }),
                }),
            new DrillType(
                "Single-tap",
                "One key only, for single-tapping speed and control.",
                new SingleTapDrill { Bpm = 160, Snap = SingleTapSnap.Half, Notes = 128 },
                new DrillParameter[]
                {
                    bpm<SingleTapDrill>("Tempo", s => s.Bpm, (s, v) => s with { Bpm = v }),
                    option<SingleTapDrill>("Notes are", new[] { ((int)SingleTapSnap.Half, "1/2"), ((int)SingleTapSnap.Quarter, "1/4") }, s => (int)s.Snap, (s, v) => s with { Snap = (SingleTapSnap)v }),
                    number<SingleTapDrill>("Notes", 16, DrillSpec.MAX_NOTES, 16, "notes", s => s.Notes, (s, v) => s with { Notes = (int)v }),
                },
                new (string, DrillSpec)[]
                {
                    ("1/2 at 180", new SingleTapDrill { Bpm = 180, Snap = SingleTapSnap.Half, Notes = 128 }),
                    ("1/4 at 120", new SingleTapDrill { Bpm = 120, Snap = SingleTapSnap.Quarter, Notes = 128 }),
                }),
            new DrillType(
                "Alternate",
                "A stream that checks you alternate keys on every note.",
                new AlternateCheckDrill { Bpm = 160, Notes = 128 },
                new DrillParameter[]
                {
                    bpm<AlternateCheckDrill>("Tempo", s => s.Bpm, (s, v) => s with { Bpm = v }),
                    number<AlternateCheckDrill>("Notes", 16, DrillSpec.MAX_NOTES, 16, "notes", s => s.Notes, (s, v) => s with { Notes = (int)v }),
                    option<AlternateCheckDrill>("Wrong key", new[] { (1, "Breaks combo"), (0, "Only counted") }, s => s.Strict ? 1 : 0, (s, v) => s with { Strict = v == 1 }),
                },
                new (string, DrillSpec)[]
                {
                    ("Strict 160", new AlternateCheckDrill { Bpm = 160, Notes = 128 }),
                    ("Lenient 190", new AlternateCheckDrill { Bpm = 190, Notes = 128, Strict = false }),
                }),
            new DrillType(
                "Rhythm",
                "Each beat a different snap, at random: reading and switching rhythms.",
                new RhythmDrill { Bpm = 150, Beats = 64 },
                new DrillParameter[]
                {
                    bpm<RhythmDrill>("Tempo", s => s.Bpm, (s, v) => s with { Bpm = v }, max: 300),
                    number<RhythmDrill>("Beats", 4, 1024, 4, "beats", s => s.Beats, (s, v) => s with { Beats = (int)v }),
                    snap("1/2", RhythmSnaps.Half),
                    snap("1/3", RhythmSnaps.Third),
                    snap("1/4", RhythmSnaps.Quarter),
                    snap("1/6", RhythmSnaps.Sixth),
                    snap("Rests", RhythmSnaps.Rest),
                },
                new (string, DrillSpec)[]
                {
                    ("Halves and quarters", new RhythmDrill { Bpm = 150, Beats = 64, Snaps = RhythmSnaps.Half | RhythmSnaps.Quarter }),
                    ("Triplets mixed in", new RhythmDrill { Bpm = 150, Beats = 64, Snaps = RhythmSnaps.Half | RhythmSnaps.Third | RhythmSnaps.Quarter }),
                    ("Everything", new RhythmDrill { Bpm = 140, Beats = 64, Snaps = RhythmSnaps.Half | RhythmSnaps.Third | RhythmSnaps.Quarter | RhythmSnaps.Sixth | RhythmSnaps.Rest }),
                }),
            new DrillType(
                "Gallop",
                "Common osu! rhythms on repeat: gallops, triples and cut streams.",
                new GallopDrill { Bpm = 180, Pattern = GallopPattern.Gallop, Beats = 64 },
                new DrillParameter[]
                {
                    bpm<GallopDrill>("Tempo", s => s.Bpm, (s, v) => s with { Bpm = v }),
                    option<GallopDrill>("Pattern", new[] { ((int)GallopPattern.Gallop, "Gallop"), ((int)GallopPattern.Triple, "Triples"), ((int)GallopPattern.CutStream, "Cut stream") },
                        s => (int)s.Pattern, (s, v) => s with { Pattern = (GallopPattern)v }),
                    number<GallopDrill>("Beats", 4, DrillSpec.MAX_NOTES / 4, 4, "beats", s => s.Beats, (s, v) => s with { Beats = (int)v }),
                },
                new (string, DrillSpec)[]
                {
                    ("Gallops 180", new GallopDrill { Bpm = 180, Pattern = GallopPattern.Gallop, Beats = 64 }),
                    ("Triples 200", new GallopDrill { Bpm = 200, Pattern = GallopPattern.Triple, Beats = 64 }),
                    ("Cut streams 190", new GallopDrill { Bpm = 190, Pattern = GallopPattern.CutStream, Beats = 64 }),
                }),
            new DrillType(
                "Ladder",
                "Streams that get faster each set while your UR stays under a limit: find your comfortable top speed.",
                new BpmLadderDrill { StartBpm = 150, StepBpm = 10, NotesPerSet = 64, MaxSets = 10 },
                new DrillParameter[]
                {
                    bpm<BpmLadderDrill>("Starting tempo", s => s.StartBpm, (s, v) => s with { StartBpm = v }),
                    number<BpmLadderDrill>("Faster by", 1, 50, 1, "BPM a set", s => s.StepBpm, (s, v) => s with { StepBpm = v }),
                    number<BpmLadderDrill>("Notes a set", 8, 512, 8, "notes", s => s.NotesPerSet, (s, v) => s with { NotesPerSet = (int)v }),
                    number<BpmLadderDrill>("UR limit", 30, 500, 10, "", s => s.MaxUnstableRate, (s, v) => s with { MaxUnstableRate = v }),
                    number<BpmLadderDrill>("Most sets", 1, 50, 1, "sets", s => s.MaxSets, (s, v) => s with { MaxSets = (int)v }),
                    option<BpmLadderDrill>("Tapping", tap_styles, s => (int)s.TapStyle, (s, v) => s with { TapStyle = (TapStyle)v }),
                },
                new (string, DrillSpec)[]
                {
                    ("From 150, +10", new BpmLadderDrill { StartBpm = 150, StepBpm = 10, NotesPerSet = 64, MaxSets = 10 }),
                    ("From 180, +5", new BpmLadderDrill { StartBpm = 180, StepBpm = 5, NotesPerSet = 64, MaxSets = 12 }),
                }),
            new DrillType(
                "Map",
                "A stream from a real beatmap, at its own tempo, or slower while you learn it.",
                new MapSectionDrill(),
                new DrillParameter[]
                {
                    bpm<MapSectionDrill>("Tempo", s => s.Bpm, (s, v) => s with { Bpm = v }),
                    option<MapSectionDrill>("Tapping", tap_styles, s => (int)s.TapStyle, (s, v) => s with { TapStyle = (TapStyle)v }),
                },
                Array.Empty<(string, DrillSpec)>())
            {
                IsChosen = true,
            },
        };

        /// <summary>The type a spec is.</summary>
        public static DrillType TypeOf(DrillSpec spec)
        {
            ArgumentNullException.ThrowIfNull(spec);
            foreach (var type in TYPES)
            {
                if (type.Default.GetType() == spec.GetType())
                    return type;
            }

            throw new ArgumentException("Unknown drill type.", nameof(spec));
        }
    }
}
