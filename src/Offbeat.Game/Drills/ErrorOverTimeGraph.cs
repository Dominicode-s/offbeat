using System;
using System.Collections.Generic;
using System.Linq;
using Offbeat.Core.Drills;
using Offbeat.Game.Graphics;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Graphics.Shapes;
using osu.Framework.Graphics.Sprites;
using osuTK;

namespace Offbeat.Game.Drills
{
    /// <summary>
    /// Hit error through a drill: for each stretch of notes, its mean (a dot) and spread (a bar, one standard deviation
    /// either side). A drifting mean or a widening bar shows where timing went, e.g. as fatigue set in.
    /// </summary>
    public partial class ErrorOverTimeGraph : CompositeDrawable
    {
        private const float graph_height = 140;
        private const double min_range_ms = 20, max_range_ms = 150;

        public ErrorOverTimeGraph(IReadOnlyList<ErrorWindow> windows)
        {
            ArgumentNullException.ThrowIfNull(windows);

            RelativeSizeAxes = Axes.X;
            Height = graph_height + 24;

            var withHits = windows.Where(w => w.Hits > 0).ToArray();
            RangeMs = Math.Clamp(withHits.Length == 0 ? min_range_ms : withHits.Max(w => Math.Abs(w.MeanErrorMs) + w.UnstableRate / 10), min_range_ms, max_range_ms);
            RangeMs = Math.Ceiling(RangeMs / 10) * 10;

            // Masked: a very wide spread stays inside the plot rather than covering the labels.
            var plot = new Container { RelativeSizeAxes = Axes.X, Height = graph_height, Masking = true };
            plot.Add(new Box { RelativeSizeAxes = Axes.X, Height = 1, Anchor = Anchor.CentreLeft, Origin = Anchor.CentreLeft, Colour = OffbeatColours.RULE });

            for (int i = 0; i < windows.Count; i++)
            {
                var w = windows[i];
                if (w.Hits == 0)
                    continue;

                float x = (i + 0.5f) / windows.Count;
                double sd = w.UnstableRate / 10;

                plot.Add(new Box
                {
                    RelativePositionAxes = Axes.X,
                    X = x,
                    Y = y(w.MeanErrorMs),
                    Width = 3,
                    Height = (float)(sd / RangeMs * graph_height),
                    Anchor = Anchor.CentreLeft,
                    Origin = Anchor.Centre,
                    Colour = OffbeatColours.MUTED,
                    Alpha = 0.6f,
                });
                plot.Add(new Circle
                {
                    RelativePositionAxes = Axes.X,
                    X = x,
                    Y = y(w.MeanErrorMs),
                    Size = new Vector2(7),
                    Anchor = Anchor.CentreLeft,
                    Origin = Anchor.Centre,
                    Colour = OffbeatColours.PAPER,
                });
            }

            string range = RangeMs.ToString("0", System.Globalization.CultureInfo.InvariantCulture);
            InternalChildren = new Drawable[]
            {
                plot,
                label($"+{range} ms late", Anchor.TopLeft, 0),
                label($"−{range} ms early", Anchor.TopLeft, graph_height - 14),
                label("Start", Anchor.TopLeft, graph_height + 6),
                label("End", Anchor.TopRight, graph_height + 6),
            };

            // Late is up.
            float y(double ms) => (float)(-Math.Clamp(ms, -RangeMs, RangeMs) / RangeMs * graph_height / 2);
        }

        /// <summary>The error shown at the top and bottom edges, in ms.</summary>
        public double RangeMs { get; }

        private static SpriteText label(string text, Anchor anchor, float y) => new SpriteText
        {
            Text = text,
            Anchor = anchor,
            Origin = anchor,
            Y = y,
            Font = OffbeatFont.Sans(OffbeatFont.LABEL),
            Colour = OffbeatColours.MUTED,
        };
    }
}
