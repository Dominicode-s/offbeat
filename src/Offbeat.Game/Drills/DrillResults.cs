using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Offbeat.Core.Drills;
using Offbeat.Game.Graphics;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Graphics.Sprites;

namespace Offbeat.Game.Drills
{
    /// <summary>
    /// A finished drill: the headline result (with the personal best, if there is one), osu!-style accuracy and timing,
    /// how timing changed through the drill, key balance and key chatter.
    /// </summary>
    public partial class DrillResults : CompositeDrawable
    {
        private static readonly CultureInfo invariant = CultureInfo.InvariantCulture;

        /// <param name="run">The run.</param>
        /// <param name="keys">The keys it was played with, to name them.</param>
        /// <param name="personalBest">The best earlier run of the same drill, if any.</param>
        public DrillResults(DrillRun run, DrillKeys keys, DrillSummary? personalBest = null)
        {
            ArgumentNullException.ThrowIfNull(run);
            ArgumentNullException.ThrowIfNull(keys);

            Run = run;
            Summary = DrillSummary.Of(run);
            IsPersonalBest = personalBest == null ? Summary.Completed : Summary.IsBetterThan(personalBest, run.Spec);
            Headline = HeadlineFor(run.Spec, Summary);
            Notes = notes(run, keys).ToList();

            RelativeSizeAxes = Axes.X;
            AutoSizeAxes = Axes.Y;

            var flow = new FillFlowContainer
            {
                RelativeSizeAxes = Axes.X,
                AutoSizeAxes = Axes.Y,
                Direction = FillDirection.Vertical,
                Spacing = new osuTK.Vector2(0, 28),
            };

            flow.Add(new FillFlowContainer
            {
                AutoSizeAxes = Axes.Both,
                Direction = FillDirection.Vertical,
                Spacing = new osuTK.Vector2(0, 12),
                Children = new Drawable[]
                {
                    text(run.Completed ? run.Spec.Describe() : run.Spec.Describe() + " · stopped", OffbeatFont.LEAD, OffbeatColours.MUTED),
                    new SpriteText { Text = Headline, Font = OffbeatFont.Mono(OffbeatFont.FIGURE), Colour = OffbeatColours.SIGNAL },
                    text(personalBestLine(run.Spec, Summary, personalBest), OffbeatFont.BODY, OffbeatColours.PAPER),
                },
            });

            // Wrong keys only mean something when notes expect a particular key.
            bool keyed = run.Sets.Any(set => set.Chart.Notes.Any(n => n.Key != KeyRole.Any));
            flow.Add(statRow(run, run.Spec, Summary, keyed));

            if (run.Spec is not SpeedTestDrill && run.Sets.Count > 0)
            {
                var analysis = DrillAnalysis.Of(run.Sets[^1]);
                if (run.Spec is BpmLadderDrill ladder)
                    flow.Add(setTable(ladder, run));

                // Only with something to plot: a run of nothing but misses has no hit error to show.
                if (analysis.OverTime.Count(w => w.Hits > 0) >= 2)
                {
                    flow.Add(new FillFlowContainer
                    {
                        RelativeSizeAxes = Axes.X,
                        AutoSizeAxes = Axes.Y,
                        Direction = FillDirection.Vertical,
                        Spacing = new osuTK.Vector2(0, 8),
                        Children = new Drawable[]
                        {
                            text(run.Spec is BpmLadderDrill ? "Hit error through the last set" : "Hit error through the drill", OffbeatFont.LABEL, OffbeatColours.MUTED),
                            Graph = new ErrorOverTimeGraph(analysis.OverTime),
                        },
                    });
                }
            }

            flow.Add(new TextFlowContainer(t =>
            {
                t.Font = OffbeatFont.Sans(OffbeatFont.BODY);
                t.Colour = OffbeatColours.PAPER;
            })
            {
                Width = 720,
                AutoSizeAxes = Axes.Y,
                ParagraphSpacing = 0.6f,
                Text = string.Join("\n", Notes),
            });

            InternalChild = flow;
        }

        public DrillRun Run { get; }

        public DrillSummary Summary { get; }

        /// <summary>The big number: accuracy, tap rate or top tempo.</summary>
        public string Headline { get; }

        /// <summary>Whether this run beats the best before it (or is the first finished one).</summary>
        public bool IsPersonalBest { get; }

        /// <summary>The lines below the stats.</summary>
        public IReadOnlyList<string> Notes { get; }

        /// <summary>The hit error over time graph, if shown.</summary>
        public ErrorOverTimeGraph? Graph { get; private set; }

        /// <summary>The big number for a run: accuracy, tap rate or top tempo.</summary>
        public static string HeadlineFor(DrillSpec spec, DrillSummary s) => spec switch
        {
            SpeedTestDrill => $"{s.TapsPerSecond.ToString("0.00", invariant)} taps/s",
            BpmLadderDrill => s.TopBpm > 0 ? $"{s.TopBpm.ToString("0.#", invariant)} BPM" : "No set cleared",

            // Ranked with wrong keys as misses, so that's the number that matters (plain accuracy is in the stats).
            AlternateCheckDrill { Strict: false } => percent(s.KeyedAccuracy),
            _ => percent(s.Accuracy),
        };

        private static string personalBestLine(DrillSpec spec, DrillSummary s, DrillSummary? best)
        {
            if (!s.Completed)
                return "Stopped early, so it doesn't count towards your best.";
            if (best == null)
                return "Your first finished run of this drill.";
            var (better, on) = s.Compare(best, spec);
            if (better)
            {
                // Say what it was won on.
                return on switch
                {
                    RankedOn.UnstableRate => $"New personal best: a tighter UR than before ({(spec is BpmLadderDrill ? best.TopSetUnstableRate : best.UnstableRate).ToString("0", invariant)}).",
                    RankedOn.KeyedAccuracy => $"New personal best: {percent(s.KeyedAccuracy)} counting wrong keys as misses (was {percent(best.KeyedAccuracy)}).",
                    _ => $"New personal best (was {HeadlineFor(spec, best)}).",
                };
            }

            return $"Personal best: {HeadlineFor(spec, best)}" + spec switch
            {
                SpeedTestDrill or BpmLadderDrill => ".",
                _ => $", UR {best.UnstableRate.ToString("0", invariant)}.",
            };
        }

        private static FillFlowContainer statRow(DrillRun run, DrillSpec spec, DrillSummary s, bool keyed)
        {
            var row = new FillFlowContainer
            {
                AutoSizeAxes = Axes.Both,
                Direction = FillDirection.Horizontal,
                Spacing = new osuTK.Vector2(56, 0),
            };

            if (spec is SpeedTestDrill)
            {
                row.Add(stat("Taps", (run.Sets.Count > 0 ? DrillAnalysis.Of(run.Sets[0]).Speed.Taps : 0).ToString(invariant)));
                row.Add(stat("BPM (1/4 notes)", (s.TapsPerSecond * 15).ToString("0", invariant)));
                return row;
            }

            if (spec is BpmLadderDrill)
                row.Add(stat("Accuracy", percent(s.Accuracy)));
            if (spec is AlternateCheckDrill { Strict: false })
                row.Add(stat("Accuracy, ignoring keys", percent(s.Accuracy)));

            row.Add(stat("Unstable rate", s.UnstableRate.ToString("0", invariant)));
            row.Add(stat("Mean error", signedMs(s.MeanErrorMs)));
            row.Add(stat("Max combo", s.MaxCombo.ToString(invariant) + "×"));
            row.Add(stat("300", s.Great.ToString(invariant)));
            row.Add(stat("100", s.Ok.ToString(invariant)));
            row.Add(stat("50", s.Meh.ToString(invariant)));
            row.Add(stat("Miss", s.Miss.ToString(invariant)));

            if (keyed)
                row.Add(stat("Wrong key", s.WrongKeys.ToString(invariant)));

            return row;
        }

        private static FillFlowContainer setTable(BpmLadderDrill ladder, DrillRun run)
        {
            var table = new FillFlowContainer
            {
                AutoSizeAxes = Axes.Both,
                Direction = FillDirection.Vertical,
                Spacing = new osuTK.Vector2(0, 4),
            };

            table.Add(text("Sets", OffbeatFont.LABEL, OffbeatColours.MUTED));

            foreach (var set in run.Sets)
            {
                var stats = set.Judge.Stats;
                bool cleared = DrillRun.LadderCleared(ladder, stats);
                table.Add(new SpriteText
                {
                    Text = $"{ladder.SetBpm(set.Set).ToString("0.#", invariant),6} BPM   {percent(stats.Accuracy),7}   UR {stats.UnstableRate.ToString("0", invariant),4}   {(cleared ? "cleared" : "not cleared")}",
                    Font = OffbeatFont.Mono(OffbeatFont.BODY),
                    Colour = cleared ? OffbeatColours.PAPER : OffbeatColours.MUTED,
                });
            }

            return table;
        }

        private static IEnumerable<string> notes(DrillRun run, DrillKeys keys)
        {
            if (run.Sets.Count == 0)
                yield break;

            var all = run.Sets.Select(DrillAnalysis.Of).ToArray();
            int early = all.Sum(a => a.EarlyHits), late = all.Sum(a => a.LateHits);
            int chatter = all.Sum(a => a.ChatterTaps.Count);

            if (run.Spec is not SpeedTestDrill && early + late > 0)
            {
                double earlyMean = mean(all.Select(a => (a.EarlyMeanMs, a.EarlyHits)));
                double lateMean = mean(all.Select(a => (a.LateMeanMs, a.LateHits)));
                yield return $"Early {early} ({signedMs(earlyMean)} on average), late {late} ({signedMs(lateMean)}).";
            }

            var primary = sum(all.Select(a => a.Primary));
            var secondary = sum(all.Select(a => a.Secondary));
            int taps = primary.Taps + secondary.Taps;

            if (taps > 0)
            {
                string first = $"{keys.PrimaryName} / left button";
                string second = $"{keys.SecondaryName} / right button";
                string balance = $"{first}: {primary.Taps} taps ({percent0(primary.Taps, taps)})";
                string other = $"{second}: {secondary.Taps} ({percent0(secondary.Taps, taps)})";

                if (run.Spec is SpeedTestDrill || primary.Hits == 0 || secondary.Hits == 0)
                    yield return $"{balance}; {other}.";
                else
                    yield return $"{balance}, mean {signedMs(primary.MeanErrorMs)}; {other}, mean {signedMs(secondary.MeanErrorMs)}.";
            }

            if (run.OffsetNanos != 0)
            {
                string ms = Math.Abs(run.OffsetNanos / 1e6).ToString("0.0", invariant);
                yield return $"Judged at your offset (you tap {ms} ms {(run.OffsetNanos > 0 ? "late" : "early")} by the sound card).";
            }

            if (chatter > 0)
            {
                yield return chatter == 1
                    ? "One press came within 10 ms of the same key's last: that's usually key chatter (a worn or bouncing switch), not a real tap."
                    : $"{chatter} presses came within 10 ms of the same key's last: that's usually key chatter (a worn or bouncing switch), not real taps.";
            }

            if (run.Spec is not SpeedTestDrill && all[^1].UnstableRateDrift is double drift && Math.Abs(drift) >= 20)
            {
                yield return drift > 0
                    ? $"Your timing loosened as the drill went on: UR was {drift.ToString("0", invariant)} higher in the last quarter than the first."
                    : $"Your timing tightened as the drill went on: UR was {(-drift).ToString("0", invariant)} lower in the last quarter than the first.";
            }
        }

        private static double mean(IEnumerable<(double Mean, int Count)> parts)
        {
            var list = parts.Where(p => p.Count > 0).ToArray();
            int n = list.Sum(p => p.Count);
            return n == 0 ? 0 : list.Sum(p => p.Mean * p.Count) / n;
        }

        private static KeyUsage sum(IEnumerable<KeyUsage> parts)
        {
            var list = parts.ToArray();
            int hits = list.Sum(p => p.Hits);
            return new KeyUsage(list.Sum(p => p.Taps), hits, hits == 0 ? 0 : list.Sum(p => p.MeanErrorMs * p.Hits) / hits);
        }

        private static string percent(double accuracy) => (accuracy * 100).ToString("0.00", invariant) + "%";

        private static string percent0(int part, int whole) => (100.0 * part / whole).ToString("0", invariant) + "%";

        private static string signedMs(double ms) => ms.ToString("+0.0;−0.0;0.0", invariant) + " ms";

        private static Stat stat(string label, string value) => new Stat(label) { Value = value };

        private static SpriteText text(string value, float size, osuTK.Graphics.Color4 colour) =>
            new SpriteText { Text = value, Font = OffbeatFont.Sans(size), Colour = colour };
    }
}
