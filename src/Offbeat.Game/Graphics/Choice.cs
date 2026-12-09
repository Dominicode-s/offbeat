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
        private T current;

        public Choice(IEnumerable<(T Value, string Label)> items, T initial)
        {
            current = initial;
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

        /// <summary>The values that can be chosen.</summary>
        public IReadOnlyList<T> Options => options.Select(o => o.Value).ToList();

        /// <summary>The selected value. Setting a value that isn't one of the options is ignored.</summary>
        public T Current
        {
            get => current;
            set
            {
                if (!options.Any(o => EqualityComparer<T>.Default.Equals(o.Value, value)))
                    return;

                bool changed = !EqualityComparer<T>.Default.Equals(current, value);
                current = value;

                foreach (var (v, option) in options)
                    option.Selected = EqualityComparer<T>.Default.Equals(v, value);

                if (changed)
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
                // A button's height, so a row of options lines up with buttons and steppers beside it.
                AutoSizeAxes = Axes.X;
                Height = OffbeatButton.HEIGHT;
                Action = select;

                Children = new Drawable[]
                {
                    text = new SpriteText
                    {
                        Text = label,
                        Anchor = Anchor.CentreLeft,
                        Origin = Anchor.CentreLeft,
                        Font = OffbeatFont.Sans(OffbeatFont.BODY, FontWeight.Medium),
                    },
                    underline = new Box
                    {
                        RelativeSizeAxes = Axes.X,
                        Height = 2,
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
