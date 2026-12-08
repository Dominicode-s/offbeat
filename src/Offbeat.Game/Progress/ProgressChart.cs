using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Offbeat.Game.Graphics;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Graphics.Lines;
using osu.Framework.Graphics.Shapes;
using osu.Framework.Graphics.Sprites;
using osu.Framework.Input.Events;
using osuTK;

namespace Offbeat.Game.Progress
{
    /// <summary>One value at one time.</summary>
    public readonly record struct ChartPoint(DateTimeOffset At, double Value);

    /// <summary>
    /// One measure over time: a line through each run's value, oldest on the left. Hovering shows a point's date and value;
    /// otherwise the latest is shown. One series, one axis.
    /// </summary>
    public partial class ProgressChart : CompositeDrawable
    {
        private const float plot_height = 160;
        private const float axis_width = 56;
        private const int max_markers = 40;

        private readonly IReadOnlyList<ChartPoint> points;
        private readonly Func<double, string> format;
        private readonly Container plot;
        private readonly SpriteText readout;
        private readonly Circle highlight;
        private float builtWidth = -1;
        private double min, max;

        /// <param name="title">What's measured, e.g. "Unstable rate".</param>
        /// <param name="points">Oldest first.</param>
        /// <param name="format">How to write a value.</param>
        /// <param name="floor">The lowest the axis may go (e.g. 0 for a rate), however much headroom it would like.</param>
        /// <param name="ceiling">The highest the axis may go (e.g. 100 for a percentage).</param>
        public ProgressChart(string title, IReadOnlyList<ChartPoint> points, Func<double, string> format, double? floor = null, double? ceiling = null)
        {
            this.points = points ?? throw new ArgumentNullException(nameof(points));
            this.format = format ?? throw new ArgumentNullException(nameof(format));

            RelativeSizeAxes = Axes.X;
            AutoSizeAxes = Axes.Y;

            (min, max) = range(points, floor, ceiling);

            InternalChild = new FillFlowContainer
            {
                RelativeSizeAxes = Axes.X,
                AutoSizeAxes = Axes.Y,
                Direction = FillDirection.Vertical,
                Spacing = new Vector2(0, 8),
                Children = new Drawable[]
                {
                    new FillFlowContainer
                    {
                        AutoSizeAxes = Axes.Both,
                        Direction = FillDirection.Horizontal,
                        Spacing = new Vector2(16, 0),
                        Children = new Drawable[]
                        {
                            new SpriteText { Text = title, Font = OffbeatFont.Sans(OffbeatFont.LABEL), Colour = OffbeatColours.MUTED },
                            readout = new SpriteText { Font = OffbeatFont.Mono(OffbeatFont.LABEL), Colour = OffbeatColours.PAPER },
                        },
                    },
                    points.Count == 0
                        ? new SpriteText { Text = "Nothing yet.", Font = OffbeatFont.Sans(OffbeatFont.BODY), Colour = OffbeatColours.MUTED }
                        : new Container
                        {
                            RelativeSizeAxes = Axes.X,
                            Height = plot_height + 20,
                            Padding = new MarginPadding { Left = axis_width },
                            Child = plot = new HoverPlot(this) { RelativeSizeAxes = Axes.X, Height = plot_height },
                        },
                },
            };

            plot ??= new Container();
            highlight = new Circle { Size = new Vector2(10), Origin = Anchor.Centre, Colour = OffbeatColours.PAPER, Alpha = 0 };
            ShowLatest();
        }

        /// <summary>What the readout says (for tests).</summary>
        public string Readout => readout.Text.ToString();

        /// <summary>The lowest and highest values on the axis.</summary>
        public (double Min, double Max) Range => (min, max);

        /// <summary>Shows point <paramref name="index"/> in the readout, as hovering would (for tests).</summary>
        public void Inspect(int index)
        {
            var p = points[index];
            readout.Text = $"{p.At.ToLocalTime().ToString("d MMM yyyy, HH:mm", CultureInfo.InvariantCulture)} · {format(p.Value)}";

            if (builtWidth > 0)
            {
                highlight.Position = position(index);
                highlight.Alpha = 1;
            }
        }

        public void ShowLatest()
        {
            readout.Text = points.Count == 0 ? string.Empty : $"Latest {format(points[^1].Value)}";
            highlight.Alpha = 0;
        }

        protected override void Update()
        {
            base.Update();

            if (points.Count > 0 && plot.DrawWidth > 0 && plot.DrawWidth != builtWidth)
                build();
        }

        private void build()
        {
            builtWidth = plot.DrawWidth;

            // The highlight outlives rebuilds: take it out before clearing (which disposes what it removes).
            if (highlight.Parent == plot)
                plot.Remove(highlight, false);
            highlight.Alpha = 0;
            plot.Clear();

            // Recessive grid: three lines, labelled.
            for (int i = 0; i <= 2; i++)
            {
                double value = min + (max - min) * i / 2;
                float y = yOf(value);
                plot.Add(new Box { RelativeSizeAxes = Axes.X, Height = 1, Y = y, Origin = Anchor.CentreLeft, Colour = OffbeatColours.RULE });
                plot.Add(new SpriteText
                {
                    Text = format(value),
                    X = -8,
                    Y = y,
                    Anchor = Anchor.TopLeft,
                    Origin = Anchor.CentreRight,
                    Font = OffbeatFont.Mono(OffbeatFont.LABEL),
                    Colour = OffbeatColours.MUTED,
                });
            }

            if (points.Count > 1)
            {
                var line = new Path
                {
                    PathRadius = 1,
                    Colour = OffbeatColours.PAPER,
                    Vertices = Enumerable.Range(0, points.Count).Select(position).ToList(),
                    Origin = Anchor.Custom,
                };

                // Vertices are plot coordinates: line the path's own box up with them.
                line.OriginPosition = line.PositionInBoundingBox(Vector2.Zero);
                plot.Add(line);
            }

            if (points.Count <= max_markers)
            {
                for (int i = 0; i < points.Count; i++)
                    plot.Add(new Circle { Size = new Vector2(8), Position = position(i), Origin = Anchor.Centre, Colour = OffbeatColours.PAPER });
            }

            plot.Add(highlight);

            string first = points[0].At.ToLocalTime().ToString("d MMM yyyy", CultureInfo.InvariantCulture);
            string last = points[^1].At.ToLocalTime().ToString("d MMM yyyy", CultureInfo.InvariantCulture);
            plot.Add(axisLabel(first, Anchor.BottomLeft));
            if (points.Count > 1)
                plot.Add(axisLabel(last, Anchor.BottomRight));
        }

        private Vector2 position(int index)
        {
            float x = points.Count == 1 ? builtWidth / 2 : builtWidth * index / (points.Count - 1);
            return new Vector2(x, yOf(points[index].Value));
        }

        private float yOf(double value) => max == min ? plot_height / 2 : (float)((max - value) / (max - min) * plot_height);

        private int nearest(float x)
        {
            if (points.Count == 1)
                return 0;
            return (int)Math.Clamp(Math.Round(x / builtWidth * (points.Count - 1)), 0, points.Count - 1);
        }

        private static SpriteText axisLabel(string text, Anchor anchor) => new SpriteText
        {
            Text = text,
            Anchor = anchor,
            Origin = anchor == Anchor.BottomLeft ? Anchor.TopLeft : Anchor.TopRight,
            Y = 6,
            Font = OffbeatFont.Sans(OffbeatFont.LABEL),
            Colour = OffbeatColours.MUTED,
        };

        /// <summary>A little headroom above and below, and a sensible span when every value is the same.</summary>
        private static (double, double) range(IReadOnlyList<ChartPoint> points, double? floor, double? ceiling)
        {
            if (points.Count == 0)
                return (0, 1);

            double lo = points.Min(p => p.Value), hi = points.Max(p => p.Value);
            double pad = hi > lo ? (hi - lo) * 0.1 : Math.Max(Math.Abs(hi) * 0.1, 1);
            double bottom = lo - pad, top = hi + pad;

            // Headroom never runs past what the measure can be (no 110% accuracy), but always keeps every point in view.
            if (floor is double f)
                bottom = Math.Max(bottom, Math.Min(f, lo));
            if (ceiling is double c)
                top = Math.Min(top, Math.Max(c, hi));

            // All at a limit (every run 100%): a span below it rather than none.
            if (top <= bottom)
                bottom = top - Math.Max(Math.Abs(top) * 0.1, 1);

            return (bottom, top);
        }

        /// <summary>The plot area: hovering anywhere picks the nearest point.</summary>
        private partial class HoverPlot : Container
        {
            private readonly ProgressChart chart;

            public HoverPlot(ProgressChart chart)
            {
                this.chart = chart;
            }

            protected override bool OnHover(HoverEvent e) => true;

            protected override bool OnMouseMove(MouseMoveEvent e)
            {
                if (chart.builtWidth > 0)
                    chart.Inspect(chart.nearest(e.MousePosition.X));
                return base.OnMouseMove(e);
            }

            protected override void OnHoverLost(HoverLostEvent e)
            {
                chart.ShowLatest();
                base.OnHoverLost(e);
            }
        }
    }
}
