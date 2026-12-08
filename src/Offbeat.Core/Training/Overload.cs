using System;
using System.Collections.Generic;
using System.Linq;
using Offbeat.Core.Drills;

namespace Offbeat.Core.Training
{
    /// <summary>
    /// Progressive overload, for plans that opt in: each session whose targets were all met raises the tempo of the
    /// sessions after it by <see cref="STEP_BPM"/>; two sessions in a row missing a target lower it by the same.
    /// Worked out afresh from the sessions done, so nothing extra is stored and restarting a plan resets it.
    /// </summary>
    public static class Overload
    {
        public const int STEP_BPM = 5;

        /// <summary>The furthest it goes either way.</summary>
        public const int MAX_BPM = 40;

        /// <summary>The tempo change for the next session, from the sessions done so far (oldest first).</summary>
        /// <remarks>
        /// Sessions without targets don't count either way. After a lowering the misses count from zero again, so it takes
        /// another two in a row to lower it further.
        /// </remarks>
        public static int Adjustment(IEnumerable<(int TargetsMet, int Targets)> sessions)
        {
            ArgumentNullException.ThrowIfNull(sessions);
            int adjustment = 0, misses = 0;

            foreach (var (met, targets) in sessions)
            {
                if (targets <= 0)
                    continue;

                if (met >= targets)
                {
                    adjustment += STEP_BPM;
                    misses = 0;
                }
                else if (++misses >= 2)
                {
                    adjustment -= STEP_BPM;
                    misses = 0;
                }

                adjustment = Math.Clamp(adjustment, -MAX_BPM, MAX_BPM);
            }

            return adjustment;
        }

        /// <summary>
        /// <paramref name="spec"/> faster or slower by <paramref name="bpm"/>, or as far as it can go that way and still be
        /// valid (a drill's own tempo limit, or a long deathstream's note limit). Speed tests and BPM ladders, which find
        /// your speed themselves, are left alone.
        /// </summary>
        public static DrillSpec Shift(DrillSpec spec, int bpm)
        {
            ArgumentNullException.ThrowIfNull(spec);

            for (int tried = bpm; tried != 0; tried -= Math.Sign(tried))
            {
                if (shiftExactly(spec, tried) is DrillSpec valid)
                    return valid;
            }

            return spec;
        }

        /// <summary>Whether <see cref="Shift(DrillSpec, int)"/> changes this kind of drill at all.</summary>
        public static bool CanShift(DrillSpec spec) => !ReferenceEquals(Shift(spec, STEP_BPM), spec) || !ReferenceEquals(Shift(spec, -STEP_BPM), spec);

        private static DrillSpec? shiftExactly(DrillSpec spec, int bpm)
        {
            double shift(double tempo) => Math.Clamp(tempo + bpm, DrillSpec.MIN_BPM, DrillSpec.MAX_BPM);

            DrillSpec shifted = spec switch
            {
                StreamDrill s => s with { Bpm = shift(s.Bpm) },
                BurstDrill s => s with { Bpm = shift(s.Bpm) },
                DeathstreamDrill s => s with { StartBpm = shift(s.StartBpm), EndBpm = shift(s.EndBpm) },
                SingleTapDrill s => s with { Bpm = shift(s.Bpm) },
                AlternateCheckDrill s => s with { Bpm = shift(s.Bpm) },
                RhythmDrill s => s with { Bpm = shift(s.Bpm) },
                GallopDrill s => s with { Bpm = shift(s.Bpm) },
                _ => spec,
            };

            if (ReferenceEquals(shifted, spec) || shifted == spec)
                return null;

            try
            {
                shifted.Validate();
                return shifted;
            }
            catch (ArgumentException)
            {
                return null;
            }
        }

        /// <summary><paramref name="session"/> with every drill shifted by <paramref name="bpm"/>.</summary>
        public static PlanSession Shift(PlanSession session, int bpm)
        {
            ArgumentNullException.ThrowIfNull(session);
            return bpm == 0 ? session : session with { Items = session.Items.Select(i => i with { Drill = Shift(i.Drill, bpm) }).ToArray() };
        }
    }
}
