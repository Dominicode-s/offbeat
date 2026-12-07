using System;
using System.Linq;

namespace Offbeat.Core.Drills
{
    /// <summary>
    /// The headline numbers of a run: what's shown, stored and compared for personal bests and leaderboards.
    /// </summary>
    /// <param name="Accuracy">osu! accuracy, 0 to 1, over every note of every set played.</param>
    /// <param name="UnstableRate">Over every hit of every set.</param>
    /// <param name="MeanErrorMs">Over every hit; positive is late.</param>
    /// <param name="MaxCombo">The longest combo in any set.</param>
    /// <param name="Great">300s.</param>
    /// <param name="Ok">100s.</param>
    /// <param name="Meh">50s.</param>
    /// <param name="Miss">Misses.</param>
    /// <param name="Taps">Every tap.</param>
    /// <param name="TapsPerSecond">For a speed test, the tap rate; otherwise 0.</param>
    /// <param name="TopBpm">For a BPM ladder, the tempo of the highest set cleared (0 if none); otherwise 0.</param>
    /// <param name="Completed">False if the player stopped early.</param>
    public sealed record DrillSummary(
        double Accuracy,
        double UnstableRate,
        double MeanErrorMs,
        int MaxCombo,
        int Great,
        int Ok,
        int Meh,
        int Miss,
        int Taps,
        double TapsPerSecond,
        double TopBpm,
        bool Completed)
    {
        public static DrillSummary Of(DrillRun run)
        {
            ArgumentNullException.ThrowIfNull(run);

            var hits = run.Sets.SelectMany(s => s.Judge.Judgements).Where(j => j.Result != HitResult.Miss).Select(j => j.OffsetNanos!.Value / 1e6).ToArray();
            var all = run.Sets.Select(s => s.Judge.Stats).ToArray();

            int great = all.Sum(s => s.Great), ok = all.Sum(s => s.Ok), meh = all.Sum(s => s.Meh), miss = all.Sum(s => s.Miss);
            int notes = great + ok + meh + miss;
            double mean = hits.Length > 0 ? hits.Average() : 0;
            double ur = hits.Length > 1 ? 10 * Math.Sqrt(hits.Sum(e => (e - mean) * (e - mean)) / hits.Length) : 0;

            double tapsPerSecond = run.Spec is SpeedTestDrill && run.Sets.Count > 0 ? DrillAnalysis.Of(run.Sets[0]).Speed.TapsPerSecond : 0;
            double topBpm = run.Spec is BpmLadderDrill ladder ? topCleared(ladder, run) : 0;

            return new DrillSummary(
                notes == 0 ? 0 : (300.0 * great + 100.0 * ok + 50.0 * meh) / (300.0 * notes),
                ur,
                mean,
                all.Length > 0 ? all.Max(s => s.MaxCombo) : 0,
                great,
                ok,
                meh,
                miss,
                all.Sum(s => s.Taps),
                tapsPerSecond,
                topBpm,
                run.Completed);
        }

        /// <summary>
        /// Whether this is a better run of the same drill than <paramref name="other"/>, by the drill's ranking: taps per
        /// second for a speed test; the highest tempo cleared, then unstable rate, for a BPM ladder; otherwise accuracy, then
        /// unstable rate. Lower unstable rate is better. A stopped run never beats a finished one.
        /// </summary>
        public bool IsBetterThan(DrillSummary other, DrillSpec spec)
        {
            ArgumentNullException.ThrowIfNull(other);
            ArgumentNullException.ThrowIfNull(spec);

            if (Completed != other.Completed)
                return Completed;

            return spec switch
            {
                SpeedTestDrill => TapsPerSecond > other.TapsPerSecond,
                BpmLadderDrill => TopBpm != other.TopBpm ? TopBpm > other.TopBpm : UnstableRate < other.UnstableRate,
                _ => Accuracy != other.Accuracy ? Accuracy > other.Accuracy : UnstableRate < other.UnstableRate,
            };
        }

        /// <summary>The tempo of the highest set that met the ladder's bar.</summary>
        private static double topCleared(BpmLadderDrill ladder, DrillRun run)
        {
            double top = 0;
            foreach (var set in run.Sets)
            {
                if (DrillRun.LadderCleared(ladder, set.Judge.Stats))
                    top = Math.Max(top, ladder.SetBpm(set.Set));
            }

            return top;
        }
    }
}
