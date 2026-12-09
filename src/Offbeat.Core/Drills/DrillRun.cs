using System;
using System.Collections.Generic;

namespace Offbeat.Core.Drills
{
    /// <summary>One played chart of a run: a drill has one, a BPM ladder one per set reached.</summary>
    /// <param name="Set">From 0.</param>
    /// <param name="Chart">The chart played.</param>
    /// <param name="Judge">Its judgements and tap log (taps in nanoseconds from the chart's first note).</param>
    public sealed record DrillSetRun(int Set, DrillChart Chart, DrillJudge Judge);

    /// <summary>A finished (or stopped) drill: everything needed to show results or re-score it.</summary>
    /// <param name="Spec">The drill.</param>
    /// <param name="OverallDifficulty">The OD it was judged at.</param>
    /// <param name="Sets">The charts played, in order.</param>
    /// <param name="Completed">False if the player stopped it early.</param>
    /// <param name="OffsetNanos">
    /// The player's audio offset taken off every tap before judging (their measured hit error), so drills are judged as
    /// osu! would at their offset. The log already has it applied; it's kept to show what was used.
    /// </param>
    public sealed record DrillRun(DrillSpec Spec, double OverallDifficulty, IReadOnlyList<DrillSetRun> Sets, bool Completed, long OffsetNanos = 0)
    {
        /// <summary>Whether the ladder carries on after a set: its UR stayed under the limit and at most a tenth of its notes were missed.</summary>
        /// <remarks>The miss limit stops a ladder climbing on the low UR of the few notes hit by someone who's stopped tapping.</remarks>
        public static bool LadderContinues(BpmLadderDrill ladder, int set, DrillStats stats) =>
            set + 1 < ladder.MaxSets && LadderCleared(ladder, stats);

        /// <summary>Whether a ladder set met the bar: UR under the limit and at most a tenth of its notes missed.</summary>
        public static bool LadderCleared(BpmLadderDrill ladder, DrillStats stats)
        {
            ArgumentNullException.ThrowIfNull(ladder);
            int notes = stats.Great + stats.Ok + stats.Meh + stats.Miss;
            return notes > 0 && stats.Miss * 10 <= notes && stats.UnstableRate <= ladder.MaxUnstableRate;
        }

        /// <summary>The tempo the metronome plays for a chart (a ramping drill plays its starting tempo, silently).</summary>
        public static double MetronomeBpm(DrillSpec spec, int set) => spec switch
        {
            StreamDrill s => s.Bpm,
            BurstDrill b => b.Bpm,
            DeathstreamDrill d => d.StartBpm,
            SingleTapDrill s => s.Bpm,
            AlternateCheckDrill a => a.Bpm,
            RhythmDrill r => r.Bpm,
            GallopDrill g => g.Bpm,
            BpmLadderDrill l => l.SetBpm(set),
            MapSectionDrill m => m.Bpm,
            _ => 120,
        };

        /// <summary>Whether a drill's tempo changes as it plays, so a steady metronome would be wrong.</summary>
        public static bool Ramps(DrillSpec spec) => spec is DeathstreamDrill d && d.StartBpm != d.EndBpm;
    }
}
