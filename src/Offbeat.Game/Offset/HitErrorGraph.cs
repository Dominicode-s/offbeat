using System;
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
    /// right (by position, never by colour alone). The zero line is a hairline.
    /// </summary>
    public partial class HitErrorGraph : CompositeDrawable
    {
        public const long BIN_WIDTH_NANOS = 4_000_000;
        public const int BINS = 25; // ±50 ms

        private const float bar_area_height = 120;

        public HitErrorGraph(HitErrorHistogram histogram)
        {
            ArgumentNullException.ThrowIfNull(histogram);

            RelativeSizeAxes = Axes.X;
            Height = bar_area_height + 24;

            int max = Math.Max(1, histogram.Counts.Max());
            var bars = new FillFlowContainer
            {
                RelativeSizeAxes = Axes.X,
                Height = bar_area_height,
                Direction = FillDirection.Horizontal,
            };

            for (int i = 0; i < histogram.Counts.Count; i++)
            {
                float fraction = (float)histogram.Counts[i] / max;
                bars.Add(new Container
                {
                    RelativeSizeAxes = Axes.Both,
                    Width = 1f / histogram.Counts.Count,
                    Padding = new MarginPadding { Horizontal = 1 },
                    Child = new Box
                    {
                        RelativeSizeAxes = Axes.Both,
                        Height = Math.Max(fraction, histogram.Counts[i] > 0 ? 0.02f : 0),
                        Anchor = Anchor.BottomCentre,
                        Origin = Anchor.BottomCentre,
                        Colour = histogram.BinCentre(i) == 0 ? OffbeatColours.PAPER : OffbeatColours.MUTED,
                    },
                });
            }

            InternalChildren = new Drawable[]
            {
                bars,
                new Box
                {
                    Width = 1,
                    Height = bar_area_height,
                    Anchor = Anchor.TopCentre,
                    Origin = Anchor.TopCentre,
                    Colour = OffbeatColours.RULE,
                },
                new Box
                {
                    RelativeSizeAxes = Axes.X,
                    Height = 1,
                    Y = bar_area_height,
                    Colour = OffbeatColours.RULE,
                },
                axisLabel($"Early  −{BINS / 2 * BIN_WIDTH_NANOS / 1_000_000} ms", Anchor.BottomLeft),
                axisLabel("0", Anchor.BottomCentre),
                axisLabel($"+{BINS / 2 * BIN_WIDTH_NANOS / 1_000_000} ms  Late", Anchor.BottomRight),
            };
        }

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
