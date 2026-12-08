using System;
using System.Collections.Generic;

namespace Offbeat.Core.Drills
{
    /// <summary>Which key a note expects. Only alternating and single-tap drills care.</summary>
    public enum KeyRole : byte
    {
        /// <summary>Any key.</summary>
        Any,

        /// <summary>The player's first key (e.g. Z).</summary>
        Primary,

        /// <summary>The player's second key (e.g. X).</summary>
        Secondary,
    }

    /// <summary>A note to hit.</summary>
    /// <param name="Index">Its position in the chart, from 0.</param>
    /// <param name="TimeNanos">When to hit it, in nanoseconds after the chart's start (the first note is usually at 0).</param>
    /// <param name="Key">The key it expects.</param>
    public readonly record struct DrillNote(int Index, long TimeNanos, KeyRole Key);

    /// <summary>A generated drill: the notes to hit, or for a speed test the limit to tap against.</summary>
    public sealed class DrillChart
    {
        public DrillChart(DrillSpec spec, IReadOnlyList<DrillNote> notes, long? timeLimitNanos = null, int? tapTarget = null)
        {
            Spec = spec ?? throw new ArgumentNullException(nameof(spec));
            Notes = notes ?? throw new ArgumentNullException(nameof(notes));
            TimeLimitNanos = timeLimitNanos;
            TapTarget = tapTarget;
        }

        public DrillSpec Spec { get; }

        /// <summary>In time order. Empty for a speed test.</summary>
        public IReadOnlyList<DrillNote> Notes { get; }

        /// <summary>For a timed speed test: how long it lasts.</summary>
        public long? TimeLimitNanos { get; }

        /// <summary>For a tap-count speed test: how many taps finish it.</summary>
        public int? TapTarget { get; }

        /// <summary>When the last note is due (or the time limit), from the start. Zero if open-ended.</summary>
        public long DurationNanos => TimeLimitNanos ?? (Notes.Count > 0 ? Notes[^1].TimeNanos : 0);
    }
}
