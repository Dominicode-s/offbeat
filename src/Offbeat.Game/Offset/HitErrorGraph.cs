using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Offbeat.Core.Scoring;
using Offbeat.Game.Graphics;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Graphics.Shapes;
using osu.Framework.Graphics.Sprites;

namespace Offbeat.Game.Offset
{
    /// <summary>
    /// osu!-style distribution of hit errors: one bar per bin, a bin centred on zero, early to the left and late to the
    /// right (by position, never by colour alone). The range grows to fit the taps (at least ±50 ms), and any taps beyond
    /// it are counted at the edges rather than dropped.
    /// </summary>
    public partial class HitErrorGraph : CompositeDrawable
    {
        public const int BINS = 25;
        private const long min_half_range_nanos = 50_000_000;
        private const long max_half_range_nanos = 250_000_000;
        private const float bar_area_height = 120;

        private static readonly CultureInfo invariant = CultureInfo.InvariantCulture;

        public HitErrorGraph(IReadOnlyCollection<long> errors)
        {
            ArgumentNullException.ThrowIfNull(errors);

            RelativeSizeAxes = Axes.X;
            Height = bar_area_height + 24;

            // Wide enough for the bulk of the taps (|mean| + 3 sd), in whole milliseconds per bin.
            var stats = HitErrorStats.From(errors);
            double wanted = Math.Abs(stats.MeanNanos) + 3 * stats.StandardDeviationNanos;
            long halfRange = Math.Clamp((long)wanted, min_half_range_nanos, max_half_range_nanos);
            // Whole even milliseconds, so the edge (12.5 bins out) is a whole millisecond and its label is exact.
            long binWidth = (long)Math.Ceiling(halfRange / (double)BINS / 1e6) * 2_000_000;
            HalfRangeNanos = binWidth * BINS / 2 + binWidth / 2;

            Histogram = new HitErrorHistogram(errors, binWidth, BINS);

            int max = Math.Max(1, Histogram.Counts.Max());
            var bars = new FillFlowContainer
            {
                RelativeSizeAxes = Axes.X,
                Height = bar_area_height,
                Direction = FillDirection.Horizontal,
            };

            for (int i = 0; i < Histogram.Counts.Count; i++)
            {
                float fraction = (float)Histogram.Counts[i] / max;
                bars.Add(new Container
                {
                    RelativeSizeAxes = Axes.Both,
                    Width = 1f / Histogram.Counts.Count,
                    Padding = new MarginPadding { Horizontal = 1 },
                    Child = new Box
                    {
                        RelativeSizeAxes = Axes.Both,
                        Height = Math.Max(fraction, Histogram.Counts[i] > 0 ? 0.02f : 0),
                        Anchor = Anchor.BottomCentre,
                        Origin = Anchor.BottomCentre,
                        Colour = Histogram.BinCentre(i) == 0 ? OffbeatColours.PAPER : OffbeatColours.MUTED,
                    },
                });
            }

            string edge = (HalfRangeNanos / 1_000_000).ToString(invariant);

            InternalChildren = new Drawable[]
            {
                // Zero line behind the bars, so it never splits the centre bar.
                new Box
                {
                    Width = 1,
                    Height = bar_area_height,
                    Anchor = Anchor.TopCentre,
                    Origin = Anchor.TopCentre,
                    Colour = OffbeatColours.RULE,
                },
                bars,
                new Box
                {
                    RelativeSizeAxes = Axes.X,
                    Height = 1,
                    Y = bar_area_height,
                    Colour = OffbeatColours.RULE,
                },
                axisLabel($"Early  −{edge} ms{overflow(Histogram.EarlyOverflow, "earlier")}", Anchor.BottomLeft),
                axisLabel("0", Anchor.BottomCentre),
                axisLabel($"{overflow(Histogram.LateOverflow, "later")}+{edge} ms  Late", Anchor.BottomRight),
            };
        }

        /// <summary>The graph covers ± this.</summary>
        public long HalfRangeNanos { get; }

        public HitErrorHistogram Histogram { get; }

        private static string overflow(int count, string which) => count == 0 ? string.Empty : which == "earlier"
            ? $"  ({count.ToString(invariant)} earlier)"
            : $"({count.ToString(invariant)} later)  ";

        private static SpriteText axisLabel(string text, Anchor anchor) => new SpriteText
        {
            Text = text,
            Anchor = anchor,
            Origin = anchor,
            Font = OffbeatFont.Sans(OffbeatFont.LABEL),
            Colour = OffbeatColours.MUTED,
        };
    }
}
