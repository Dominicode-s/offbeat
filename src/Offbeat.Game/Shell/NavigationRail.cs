using System;
using System.Collections.Generic;
using Offbeat.Game.Graphics;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Graphics.Shapes;
using osu.Framework.Graphics.Sprites;
using osu.Framework.Input.Events;

namespace Offbeat.Game.Shell
{
    /// <summary>
    /// The plain text list down the left edge. The current item gets a 2 px <see cref="OffbeatColours.SIGNAL"/> bar.
    /// </summary>
    public partial class NavigationRail : Container
    {
        public const float WIDTH = 220;

        private readonly FillFlowContainer<Item> items;

        /// <summary>Raised when the user picks an item (by its index in the order added).</summary>
        public event Action<int>? Selected;

        public NavigationRail()
        {
            RelativeSizeAxes = Axes.Y;
            Width = WIDTH;

            Children = new Drawable[]
            {
                new Box { RelativeSizeAxes = Axes.Both, Colour = OffbeatColours.INK },
                new Box
                {
                    RelativeSizeAxes = Axes.Y,
                    Width = 1,
                    Anchor = Anchor.TopRight,
                    Origin = Anchor.TopRight,
                    Colour = OffbeatColours.RULE,
                },
                new FillFlowContainer
                {
                    RelativeSizeAxes = Axes.X,
                    AutoSizeAxes = Axes.Y,
                    Direction = FillDirection.Vertical,
                    Padding = new MarginPadding { Top = 48, Horizontal = 32 },
                    Spacing = new osuTK.Vector2(0, 48),
                    Children = new Drawable[]
                    {
                        new Wordmark(),
                        items = new FillFlowContainer<Item>
                        {
                            RelativeSizeAxes = Axes.X,
                            AutoSizeAxes = Axes.Y,
                            Direction = FillDirection.Vertical,
                            Spacing = new osuTK.Vector2(0, 4),
                        },
                    },
                },
            };
        }

        public IReadOnlyList<Item> Items => items.Children;

        /// <param name="title">The item's text.</param>
        /// <param name="startsGroup">Whether to leave a gap above it, setting it apart from the items before (e.g. the tools).</param>
        public void Add(string title, bool startsGroup = false)
        {
            int index = items.Count;
            items.Add(new Item(title, () => Selected?.Invoke(index)) { Margin = new MarginPadding { Top = startsGroup ? 24 : 0 } });
        }

        /// <summary>Marks the item at <paramref name="index"/> as current (doesn't raise <see cref="Selected"/>).</summary>
        public void SetCurrent(int index)
        {
            for (int i = 0; i < items.Count; i++)
                items[i].Current = i == index;
        }

        public partial class Item : ClickableContainer
        {
            private readonly SpriteText text;
            private readonly Box bar;

            public Item(string title, Action select)
            {
                RelativeSizeAxes = Axes.X;
                Height = 40;
                Action = select;

                Children = new Drawable[]
                {
                    bar = new Box
                    {
                        Width = 2,
                        RelativeSizeAxes = Axes.Y,
                        Height = 0.6f,
                        Anchor = Anchor.CentreLeft,
                        Origin = Anchor.CentreLeft,
                        X = -16,
                        Colour = OffbeatColours.SIGNAL,
                        Alpha = 0,
                    },
                    text = new SpriteText
                    {
                        Text = title,
                        Anchor = Anchor.CentreLeft,
                        Origin = Anchor.CentreLeft,
                        Font = OffbeatFont.Sans(OffbeatFont.BODY, FontWeight.Medium),
                        Colour = OffbeatColours.MUTED,
                    },
                };
            }

            public string Title => text.Text.ToString();

            public bool Current
            {
                get;
                set
                {
                    field = value;
                    bar.FadeTo(value ? 1 : 0, 80);
                    updateColour();
                }
            }

            protected override bool OnHover(HoverEvent e)
            {
                updateColour();
                return base.OnHover(e);
            }

            protected override void OnHoverLost(HoverLostEvent e)
            {
                updateColour();
                base.OnHoverLost(e);
            }

            private void updateColour() => text.FadeColour(Current || IsHovered ? OffbeatColours.PAPER : OffbeatColours.MUTED, 80);
        }

        /// <summary>
        /// The name set in the sans face, with a small accent square sitting just off the baseline grid: the one
        /// decorative touch, and a quiet pun on the name.
        /// </summary>
        private sealed partial class Wordmark : CompositeDrawable
        {
            public Wordmark()
            {
                AutoSizeAxes = Axes.Both;

                InternalChildren = new Drawable[]
                {
                    new SpriteText
                    {
                        Text = "offbeat",
                        Font = OffbeatFont.Sans(OffbeatFont.WORDMARK, FontWeight.SemiBold),
                        Colour = OffbeatColours.PAPER,
                    },
                    new Box
                    {
                        Size = new osuTK.Vector2(5),
                        Anchor = Anchor.TopRight,
                        Origin = Anchor.TopLeft,
                        Position = new osuTK.Vector2(4, 8),
                        Colour = OffbeatColours.SIGNAL,
                    },
                };
            }
        }
    }
}
