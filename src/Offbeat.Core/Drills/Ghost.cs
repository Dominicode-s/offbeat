using System;
using System.Collections.Generic;

namespace Offbeat.Core.Drills
{
    /// <summary>
    /// A recorded run played back alongside a live one: where it stood at the same moment of the same set, judged afresh
    /// from its taps, so the two can be compared as they go.
    /// </summary>
    public sealed class Ghost
    {
        private readonly DrillRun run;
        private readonly HitWindows windows;
        private int set = -1;
        private DrillJudge? judge;
        private int next;
        private long last = long.MinValue;

        /// <param name="run">The run to race.</param>
        /// <param name="label">Whose it is, for showing: "Your best", "peppy".</param>
        public Ghost(DrillRun run, string label)
        {
            this.run = run ?? throw new ArgumentNullException(nameof(run));
            Label = label ?? throw new ArgumentNullException(nameof(label));
            windows = new HitWindows(run.OverallDifficulty);
        }

        public string Label { get; }

        public DrillRun Run => run;

        /// <summary>
        /// The ghost's stats at <paramref name="nowNanos"/> into set <paramref name="setIndex"/> (the same clock as the live
        /// run's: from the set's start, or for a speed test from the first tap). Null if the ghost never reached that set.
        /// </summary>
        /// <remarks>Cheap when called with times that move forward, as a frame loop does: only the new taps are judged.</remarks>
        public DrillStats? At(int setIndex, long nowNanos)
        {
            if (setIndex < 0 || setIndex >= run.Sets.Count)
                return null;

            var recorded = run.Sets[setIndex];
            if (setIndex != set || nowNanos < last || judge == null)
            {
                set = setIndex;
                judge = new DrillJudge(recorded.Chart, windows);
                next = 0;
            }

            last = nowNanos;
            IReadOnlyList<DrillTap> taps = recorded.Judge.Taps;
            while (next < taps.Count && taps[next].TimeNanos <= nowNanos)
                judge.Tap(taps[next++]);

            return judge.Snapshot(nowNanos);
        }

        /// <summary>Its final stats for a set (or null if it never got there).</summary>
        public DrillStats? Final(int setIndex) => setIndex >= 0 && setIndex < run.Sets.Count ? run.Sets[setIndex].Judge.Stats : null;
    }
}
