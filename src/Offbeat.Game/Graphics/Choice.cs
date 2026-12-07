using System;
using System.Collections.Generic;
using System.Linq;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Graphics.Shapes;
using osu.Framework.Graphics.Sprites;
using osu.Framework.Input.Events;

namespace Offbeat.Game.Graphics
{
    /// <summary>
    /// A row of plain text options, one selected (paper text with a hairline underline), per docs/design.md: no pills,
    /// no fills.
    /// </summary>
    public partial class Choice<T> : FillFlowContainer
        where T : notnull
    {
        private readonly List<(T Value, Option Option)> options = new List<(T, Option)>();

        public Choice(IEnumerable<(T Value, string Label)> items, T initial)
        {
            AutoSizeAxes = Axes.Both;
            Direction = FillDirection.Horizontal;
            Spacing = new osuTK.Vector2(24, 0);

            foreach (var (value, label) in items)
            {
                var option = new Option(label, () => Current = value);
                options.Add((value, option));
                Add(option);
            }

            Current = initial;
        }

        public event Action<T>? Changed;

        public T Current
        {
            get => options.Single(o => o.Option.Selected).Value;
            set
            {
                foreach (var (v, option) in options)
                    option.Selected = EqualityComparer<T>.Default.Equals(v, value);
                Changed?.Invoke(value);
            }
        }

        private partial class Option : ClickableContainer
        {
            private readonly SpriteText text;
            private readonly Box underline;
            private bool selected;

            public Option(string label, Action select)
            {
                AutoSizeAxes = Axes.Both;
                Action = select;

                Children = new Drawable[]
                {
                    text = new SpriteText
                    {
                        Text = label,
                        Font = OffbeatFont.Sans(OffbeatFont.BODY, FontWeight.Medium),
                        Margin = new MarginPadding { Bottom = 8 },
                    },
                    underline = new Box
                    {
                        RelativeSizeAxes = Axes.X,
                        Height = 1,
                        Anchor = Anchor.BottomLeft,
                        Origin = Anchor.BottomLeft,
                        Colour = OffbeatColours.PAPER,
                    },
                };
            }

            public bool Selected
            {
                get => selected;
                set
                {
                    selected = value;
                    updateState();
                }
            }

            protected override bool OnHover(HoverEvent e)
            {
                updateState();
                return base.OnHover(e);
            }

            protected override void OnHoverLost(HoverLostEvent e)
            {
                updateState();
                base.OnHoverLost(e);
            }

            private void updateState()
            {
                text.FadeColour(selected || IsHovered ? OffbeatColours.PAPER : OffbeatColours.MUTED, 80);
                underline.FadeTo(selected ? 1 : 0, 80);
            }
        }
    }
}
