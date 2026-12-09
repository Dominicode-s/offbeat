using System;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Graphics.Shapes;
using osu.Framework.Input.Events;

namespace Offbeat.Game.Graphics
{
    /// <summary>
    /// The frame of a stepper: − and + either side of a value, in one outlined box the height of a button, with hairlines
    /// between the parts.
    /// </summary>
    public partial class StepperBox : CompositeDrawable
    {
        public StepperBox(Drawable value, Action decrease, Action increase, float valueWidth = 104)
        {
            AutoSizeAxes = Axes.X;
            Height = OffbeatButton.HEIGHT;
            Masking = true;
            CornerRadius = 2;
            BorderThickness = 1;
            BorderColour = OffbeatColours.EDGE;

            value.Anchor = Anchor.Centre;
            value.Origin = Anchor.Centre;

            // A border only draws over content, so the box needs a fill of its own.
            AddInternal(new Box { RelativeSizeAxes = Axes.Both, Colour = OffbeatColours.INK });
            AddInternal(new FillFlowContainer
            {
                AutoSizeAxes = Axes.X,
                RelativeSizeAxes = Axes.Y,
                Direction = FillDirection.Horizontal,
                Children = new Drawable[]
                {
                    new StepButton("−", decrease),
                    divider(),
                    new Container { Width = valueWidth, RelativeSizeAxes = Axes.Y, Child = value },
                    divider(),
                    new StepButton("+", increase),
                },
            });
        }

        private static Box divider() => new Box { Width = 1, RelativeSizeAxes = Axes.Y, Colour = OffbeatColours.EDGE };

        /// <summary>The − or + button.</summary>
        public partial class StepButton : ClickableContainer
        {
            private readonly Box background;

            /// <summary>"−" or "+".</summary>
            public string Symbol { get; }

            public StepButton(string text, Action action)
            {
                Symbol = text;
                Action = action;
                Width = OffbeatButton.HEIGHT;
                RelativeSizeAxes = Axes.Y;
                Children = new Drawable[]
                {
                    background = new Box { RelativeSizeAxes = Axes.Both, Colour = OffbeatColours.SURFACE, Alpha = 0 },
                    // Drawn, not typed: glyphs for − and + sit at different heights in the font.
                    bar(10, 2),
                };

                if (text == "+")
                    AddInternal(bar(2, 10));
            }

            private static Box bar(float width, float height) => new Box
            {
                Size = new osuTK.Vector2(width, height),
                Anchor = Anchor.Centre,
                Origin = Anchor.Centre,
                Colour = OffbeatColours.PAPER,
            };

            protected override bool OnHover(HoverEvent e)
            {
                background.FadeIn(80);
                return base.OnHover(e);
            }

            protected override void OnHoverLost(HoverLostEvent e)
            {
                background.FadeOut(80);
                base.OnHoverLost(e);
            }
        }
    }
}
