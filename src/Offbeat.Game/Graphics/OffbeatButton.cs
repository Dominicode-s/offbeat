using System;
using osu.Framework.Extensions.Color4Extensions;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Shapes;
using osu.Framework.Graphics.Sprites;
using osu.Framework.Input.Events;

namespace Offbeat.Game.Graphics
{
    /// <summary>
    /// A flat button, per docs/design.md: <see cref="HEIGHT"/> tall, a 1 px outline, 2 px corners, no shadows or gradients.
    /// The screen's primary action is filled with <see cref="OffbeatColours.SIGNAL"/>; there's only ever one.
    /// </summary>
    public partial class OffbeatButton : osu.Framework.Graphics.Containers.ClickableContainer
    {
        /// <summary>The height of every control (buttons, steppers, text boxes, options), so rows of them line up.</summary>
        public const float HEIGHT = 32;

        private const float padding = 14;

        private readonly Box fill;
        private readonly SpriteText label;
        private bool primary;

        /// <summary>Whether it's the screen's main action, filled with the signal colour.</summary>
        public bool IsPrimary => primary;

        public OffbeatButton(string text, Action action, bool primary = false)
        {
            this.primary = primary;
            Action = action;
            Height = HEIGHT;
            Masking = true;
            CornerRadius = 2;
            BorderThickness = 1;

            Children = new Drawable[]
            {
                fill = new Box { RelativeSizeAxes = Axes.Both },
                label = new SpriteText
                {
                    Text = text,
                    Anchor = Anchor.CentreLeft,
                    Origin = Anchor.CentreLeft,
                    X = padding,
                    Font = OffbeatFont.Sans(OffbeatFont.BODY, FontWeight.Medium),
                },
            };
        }

        public string Text
        {
            get => label.Text.ToString();
            set => label.Text = value;
        }

        /// <summary>
        /// Whether this is the screen's primary action (accent fill). Turn it off once something else on the screen
        /// carries the accent, e.g. a result: docs/design.md allows one or two accented things per screen.
        /// </summary>
        public bool Primary
        {
            get => primary;
            set
            {
                primary = value;
                updateState();
            }
        }

        protected override void LoadComplete()
        {
            base.LoadComplete();
            Enabled.BindValueChanged(_ => updateState(), true);
            FinishTransforms(true);
        }

        protected override void Update()
        {
            base.Update();

            // Sized to the label in whole pixels: a fractional width blurs the outline's right edge away.
            Width = MathF.Ceiling(label.DrawWidth + 2 * padding);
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
            bool hovered = IsHovered && Enabled.Value;

            if (!Enabled.Value)
            {
                fill.FadeColour(OffbeatColours.INK, 80);
                label.FadeColour(OffbeatColours.MUTED, 80);
                BorderColour = OffbeatColours.RULE;
            }
            else if (primary)
            {
                var colour = hovered ? OffbeatColours.SIGNAL.Lighten(0.15f) : OffbeatColours.SIGNAL;
                fill.FadeColour(colour, 80);
                label.FadeColour(OffbeatColours.INK, 80);
                BorderColour = colour;
            }
            else
            {
                fill.FadeColour(hovered ? OffbeatColours.SURFACE : OffbeatColours.INK, 80);
                label.FadeColour(OffbeatColours.PAPER, 80);
                BorderColour = hovered ? OffbeatColours.MUTED : OffbeatColours.EDGE;
            }
        }
    }
}
