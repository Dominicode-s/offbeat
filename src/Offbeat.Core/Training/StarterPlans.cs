using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Offbeat.Core.Drills;

namespace Offbeat.Core.Training
{
    /// <summary>Plans that come with Offbeat.</summary>
    /// <remarks>
    /// Players' progress is recorded against a starter plan's name and session numbers: renaming one, or adding or
    /// removing sessions anywhere but the end, needs a new name.
    /// </remarks>
    public static class StarterPlans
    {
        public static readonly IReadOnlyList<TrainingPlan> ALL = new[] { streamStamina(), accuracyFundamentals(), speedRamp() };

        /// <summary>Four weeks, three sessions a week: streams and deathstreams creeping up in tempo and length.</summary>
        private static TrainingPlan streamStamina()
        {
            var sessions = new List<PlanSession>();

            for (int week = 0; week < 4; week++)
            {
                double bpm = 170 + week * 5;
                for (int day = 0; day < 3; day++)
                {
                    sessions.Add(new PlanSession($"Week {week + 1}, session {day + 1}", new[]
                    {
                        new PlanItem(new StreamDrill { Bpm = bpm - 10, Notes = 64 }, 1),
                        new PlanItem(new StreamDrill { Bpm = bpm, Notes = 128 + day * 64 }, 3, new PlanTarget(MaxUnstableRate: 150)),
                        new PlanItem(new BurstDrill { Bpm = bpm + 10, BurstSize = 7, GapQuarters = 3, Bursts = 24 }, 2, new PlanTarget(MinAccuracy: 0.9)),
                        new PlanItem(new DeathstreamDrill { StartBpm = bpm - 5, EndBpm = bpm - 5, Seconds = 30 + week * 15 + day * 5 }, 1, new PlanTarget(MaxUnstableRate: 170)),
                    }));
                }
            }

            return new TrainingPlan("Stream stamina · 4 weeks",
                "Three sessions a week of streams and deathstreams, a little faster and longer each week. Hold your UR down as they grow.",
                sessions);
        }

        /// <summary>Slower drills aimed at hitting every note cleanly.</summary>
        private static TrainingPlan accuracyFundamentals()
        {
            var sessions = new List<PlanSession>();

            for (int i = 0; i < 8; i++)
            {
                double bpm = 140 + i * 5;
                sessions.Add(new PlanSession($"Session {i + 1}", new[]
                {
                    new PlanItem(new SingleTapDrill { Bpm = bpm, Snap = SingleTapSnap.Half, Notes = 64 }, 2, new PlanTarget(MinAccuracy: 0.97)),
                    new PlanItem(new RhythmDrill { Bpm = bpm, Beats = 32, Snaps = RhythmSnaps.Half | RhythmSnaps.Third | RhythmSnaps.Quarter }, 2,
                        new PlanTarget(MinAccuracy: 0.95)),
                    new PlanItem(new AlternateCheckDrill { Bpm = bpm + 10, Notes = 64, Strict = false }, 2, new PlanTarget(MinAccuracy: 0.95)),
                    new PlanItem(new GallopDrill { Bpm = bpm + 20, Pattern = GallopPattern.Gallop, Beats = 32 }, 1, new PlanTarget(MinAccuracy: 0.95)),
                }));
            }

            return new TrainingPlan("Accuracy fundamentals",
                "Single-taps, mixed rhythms, alternation and gallops at a comfortable tempo, aiming for clean 300s rather than speed.",
                sessions);
        }

        /// <summary>Speed tests and ladders, pushing the top tempo up session by session.</summary>
        private static TrainingPlan speedRamp()
        {
            var sessions = Enumerable.Range(0, 10).Select(i => new PlanSession(
                $"Session {(i + 1).ToString(CultureInfo.InvariantCulture)}",
                new[]
                {
                    new PlanItem(new SpeedTestDrill { Seconds = 10 }, 2),
                    new PlanItem(new BpmLadderDrill { StartBpm = 160 + i * 4, StepBpm = 5, NotesPerSet = 48, MaxUnstableRate = 160, MaxSets = 10 }, 1),
                    new PlanItem(new StreamDrill { Bpm = 190 + i * 3, Notes = 64 }, 2, new PlanTarget(MaxUnstableRate: 160)),
                })).ToList();

            return new TrainingPlan("Speed ramp",
                "Speed tests and BPM ladders to push your top speed, with short streams just under it to make it stick.",
                sessions);
        }
    }
}
