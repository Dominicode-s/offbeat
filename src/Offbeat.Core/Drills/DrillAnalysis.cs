using System;
using System.Collections.Generic;
using System.Linq;

namespace Offbeat.Core.Drills
{
    /// <summary>A stretch of a chart's hits, for seeing how timing changed over the drill (e.g. fatigue).</summary>
    /// <param name="FirstNote">Index of its first note.</param>
    /// <param name="Notes">How many notes it covers.</param>
    /// <param name="StartNanos">Chart time of its first note.</param>
    /// <param name="Hits">Notes hit (not missed) in it.</param>
    /// <param name="MeanErrorMs">Mean hit error of its hits; positive is late. 0 with no hits.</param>
    /// <param name="UnstableRate">Its hits' unstable rate. 0 with fewer than two hits.</param>
    public readonly record struct ErrorWindow(int FirstNote, int Notes, long StartNanos, int Hits, double MeanErrorMs, double UnstableRate);

    /// <summary>One key's share of a run.</summary>
    /// <param name="Taps">Every press of it.</param>
    /// <param name="Hits">Notes it hit.</param>
    /// <param name="MeanErrorMs">Mean error of those hits; positive is late. 0 with no hits.</param>
    public readonly record struct KeyUsage(int Taps, int Hits, double MeanErrorMs);

    /// <summary>What a played chart says about the player's timing: the drill results screen shows this.</summary>
    public sealed class DrillAnalysis
    {
        /// <summary>Two presses of the same key closer than this are chatter (a switch bouncing), not two taps.</summary>
        public const long CHATTER_NANOS = 10_000_000;

        /// <summary>Hit error over time is shown in about this many windows.</summary>
        public const int TARGET_WINDOWS = 16;

        /// <summary>The smallest window, in notes, so each one's UR means something.</summary>
        public const int MIN_WINDOW_NOTES = 8;

        private DrillAnalysis(DrillSetRun set)
        {
            Set = set;
            var judge = set.Judge;
            Stats = judge.Stats;

            var hits = judge.Judgements.Where(j => j.Result != HitResult.Miss).ToArray();
            var early = hits.Where(j => j.OffsetNanos < 0).Select(j => j.OffsetNanos!.Value / 1e6).ToArray();
            var late = hits.Where(j => j.OffsetNanos > 0).Select(j => j.OffsetNanos!.Value / 1e6).ToArray();

            EarlyHits = early.Length;
            LateHits = late.Length;
            EarlyMeanMs = early.Length > 0 ? early.Average() : 0;
            LateMeanMs = late.Length > 0 ? late.Average() : 0;

            OverTime = windows(set.Chart, judge.Judgements);
            Primary = usage(judge, TapKey.Primary);
            Secondary = usage(judge, TapKey.Secondary);
            ChatterTaps = chatter(judge.Taps);
        }

        public static DrillAnalysis Of(DrillSetRun set) => new DrillAnalysis(set ?? throw new ArgumentNullException(nameof(set)));

        public DrillSetRun Set { get; }

        public DrillStats Stats { get; }

        /// <summary>Hits before their note.</summary>
        public int EarlyHits { get; }

        /// <summary>Hits after their note.</summary>
        public int LateHits { get; }

        /// <summary>Mean error of the early hits (negative), or 0.</summary>
        public double EarlyMeanMs { get; }

        /// <summary>Mean error of the late hits (positive), or 0.</summary>
        public double LateMeanMs { get; }

        /// <summary>Hit error through the chart, in order. Empty for a speed test.</summary>
        public IReadOnlyList<ErrorWindow> OverTime { get; }

        public KeyUsage Primary { get; }

        public KeyUsage Secondary { get; }

        /// <summary>Indices (in the tap log) of presses that came within <see cref="CHATTER_NANOS"/> of the same key's previous press.</summary>
        public IReadOnlyList<int> ChatterTaps { get; }

        /// <summary>
        /// The UR of the last quarter of the chart's hits minus that of the first quarter: positive means timing got
        /// looser as the drill went on. Null with too few hits to say.
        /// </summary>
        public double? UnstableRateDrift
        {
            get
            {
                var errors = Set.Judge.Judgements.Where(j => j.Result != HitResult.Miss).Select(j => j.OffsetNanos!.Value / 1e6).ToArray();
                int quarter = errors.Length / 4;
                if (quarter < MIN_WINDOW_NOTES)
                    return null;

                return unstableRate(errors.AsSpan(errors.Length - quarter)) - unstableRate(errors.AsSpan(0, quarter));
            }
        }

        /// <summary>
        /// For a speed test: the taps that count (not chatter), the time, and the rate. A timed test's rate is over its whole
        /// time limit, whenever the tapping stopped; a counted test's is over the time it took to reach its target, and is 0
        /// if it didn't.
        /// </summary>
        public (int Taps, double Seconds, double TapsPerSecond) Speed
        {
            get
            {
                var taps = Set.Judge.Taps;
                var chatter = new HashSet<int>(ChatterTaps);

                // Only taps inside the test count (the player stops recording there, but a log might not).
                if (Set.Chart.TimeLimitNanos is long limit)
                {
                    int counted = 0;
                    for (int i = 0; i < taps.Count; i++)
                    {
                        if (!chatter.Contains(i) && taps[i].TimeNanos >= 0 && taps[i].TimeNanos <= limit)
                            counted++;
                    }

                    double seconds = limit / 1e9;
                    return (counted, seconds, seconds > 0 ? counted / seconds : 0);
                }

                if (Set.Chart.TapTarget is int target)
                {
                    int within = Math.Min(target, taps.Count);
                    int counted = within - chatter.Count(i => i < within);

                    if (taps.Count < target || target < 2)
                        return (counted, 0, 0);

                    // n taps span n − 1 intervals; chatter doesn't count, but the clock ran until the target was reached.
                    double seconds = (taps[target - 1].TimeNanos - taps[0].TimeNanos) / 1e9;
                    return (counted, seconds, seconds > 0 ? (counted - 1) / seconds : 0);
                }

                return (taps.Count - chatter.Count, 0, 0);
            }
        }

        private static List<ErrorWindow> windows(DrillChart chart, IReadOnlyList<Judgement> judgements)
        {
            var result = new List<ErrorWindow>();
            int notes = judgements.Count;
            if (notes == 0)
                return result;

            // Split evenly, so no window is a short leftover: at most TARGET_WINDOWS, each at least MIN_WINDOW_NOTES (when
            // there are that many notes at all).
            int windowCount = Math.Clamp(notes / MIN_WINDOW_NOTES, 1, TARGET_WINDOWS);
            var errors = new List<double>(notes / windowCount + 1);

            for (int w = 0; w < windowCount; w++)
            {
                int start = (int)((long)w * notes / windowCount);
                int count = (int)((long)(w + 1) * notes / windowCount) - start;
                errors.Clear();

                for (int i = start; i < start + count; i++)
                {
                    if (judgements[i].Result != HitResult.Miss)
                        errors.Add(judgements[i].OffsetNanos!.Value / 1e6);
                }

                result.Add(new ErrorWindow(
                    start,
                    count,
                    chart.Notes[start].TimeNanos,
                    errors.Count,
                    errors.Count > 0 ? errors.Average() : 0,
                    errors.Count >= 2 ? unstableRate(errors.ToArray()) : 0));
            }

            return result;
        }

        private static KeyUsage usage(DrillJudge judge, TapKey key)
        {
            int taps = judge.Taps.Count(t => t.Key == key);
            var hits = judge.Judgements.Where(j => j.Key == key && j.Result != HitResult.Miss).Select(j => j.OffsetNanos!.Value / 1e6).ToArray();
            return new KeyUsage(taps, hits.Length, hits.Length > 0 ? hits.Average() : 0);
        }

        private static List<int> chatter(IReadOnlyList<DrillTap> taps)
        {
            var result = new List<int>();
            long?[] last = new long?[2];

            for (int i = 0; i < taps.Count; i++)
            {
                int k = (int)taps[i].Key;
                if (last[k] is long previous && taps[i].TimeNanos - previous < CHATTER_NANOS)
                    result.Add(i);
                last[k] = taps[i].TimeNanos;
            }

            return result;
        }

        /// <summary>osu!'s unstable rate: 10 × the population standard deviation, in ms.</summary>
        private static double unstableRate(ReadOnlySpan<double> errors)
        {
            if (errors.Length < 2)
                return 0;

            double mean = 0;
            foreach (double e in errors)
                mean += e;
            mean /= errors.Length;

            double sum = 0;
            foreach (double e in errors)
                sum += (e - mean) * (e - mean);

            return 10 * Math.Sqrt(sum / errors.Length);
        }
    }
}
