using System;
using Offbeat.Core.Drills;
using Offbeat.Game.Graphics;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Graphics.Shapes;
using osuTK;

namespace Offbeat.Game.Drills
{
    /// <summary>
    /// osu!'s hit error bar: the 300, 100 and 50 windows as coloured bands, early to the left and late to the right, with
    /// a tick for each recent hit and a marker at their mean.
    /// </summary>
    public partial class HitErrorBar : CompositeDrawable
    {
        private const int max_ticks = 48;
        private const double tick_life_ms = 4000;
        private const float bar_width = 480;

        private readonly HitWindows windows;
        private readonly Box[] ticks = new Box[max_ticks];
        private readonly Box meanMarker;
        private int nextTick;
        private int ticksShown;

        public HitErrorBar(HitWindows windows)
        {
            this.windows = windows ?? throw new ArgumentNullException(nameof(windows));

            Size = new Vector2(bar_width, 28);

            var container = new Container { RelativeSizeAxes = Axes.Both };
            InternalChild = container;

            // Bands, widest first so narrower ones draw on top.
            container.Add(band(windows.MehNanos, OffbeatColours.HIT_50));
            container.Add(band(windows.OkNanos, OffbeatColours.HIT_100));
            container.Add(band(windows.GreatNanos, OffbeatColours.HIT_300));
            container.Add(new Box { Width = 2, Height = 28, Anchor = Anchor.Centre, Origin = Anchor.Centre, Colour = OffbeatColours.PAPER });

            for (int i = 0; i < max_ticks; i++)
            {
                container.Add(ticks[i] = new Box
                {
                    Width = 2,
                    Height = 20,
                    Anchor = Anchor.Centre,
                    Origin = Anchor.Centre,
                    Colour = OffbeatColours.PAPER,
                    Alpha = 0,
                });
            }

            container.Add(meanMarker = new Box
            {
                Size = new Vector2(8, 3),
                Anchor = Anchor.BottomCentre,
                Origin = Anchor.TopCentre,
                Y = 2,
                Colour = OffbeatColours.PAPER,
                Alpha = 0,
            });
        }

        /// <summary>Hits shown so far (for tests).</summary>
        public int TicksShown => ticksShown;

        /// <summary>Adds a hit <paramref name="offsetNanos"/> off its note (positive is late).</summary>
        public void Add(long offsetNanos)
        {
            var tick = ticks[nextTick];
            nextTick = (nextTick + 1) % max_ticks;
            ticksShown++;

            tick.X = position(offsetNanos);
            tick.FinishTransforms();
            tick.FadeTo(0.9f).FadeOut(tick_life_ms, Easing.In);
        }

        /// <summary>Moves the mean marker.</summary>
        public void SetMean(double meanMs)
        {
            meanMarker.Alpha = 1;
            meanMarker.MoveToX(position((long)(meanMs * 1e6)), 200, Easing.OutQuint);
        }

        public void Clear()
        {
            foreach (var t in ticks)
            {
                t.FinishTransforms();
                t.Alpha = 0;
            }

            meanMarker.Alpha = 0;
            ticksShown = 0;
        }

        private float position(long offsetNanos) =>
            (float)(Math.Clamp((double)offsetNanos / windows.MehNanos, -1, 1) * (bar_width / 2));

        private Box band(long halfWidthNanos, osuTK.Graphics.Color4 colour) => new Box
        {
            Width = (float)halfWidthNanos / windows.MehNanos * bar_width,
            Height = 6,
            Anchor = Anchor.Centre,
            Origin = Anchor.Centre,
            Colour = colour,
            Alpha = 0.8f,
        };
    }
}
