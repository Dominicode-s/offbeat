using System;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Graphics.Shapes;
using osu.Framework.Graphics.Sprites;
using osu.Framework.Input.Events;

namespace Offbeat.Game.Graphics
{
    /// <summary>
    /// A flat button: a hairline outline and a label, per docs/design.md (no fills, shadows or gradients).
    /// The primary action on a screen uses <see cref="OffbeatColours.SIGNAL"/> for its label.
    /// </summary>
    public partial class OffbeatButton : ClickableContainer
    {
        private readonly Box outline;
        private readonly SpriteText label;
        private readonly bool primary;

        public OffbeatButton(string text, Action action, bool primary = false)
        {
            this.primary = primary;
            Action = action;
            AutoSizeAxes = Axes.Both;

            Children = new Drawable[]
            {
                new Container
                {
                    RelativeSizeAxes = Axes.Both,
                    Masking = true,
                    BorderThickness = 1,
                    BorderColour = OffbeatColours.RULE,
                    Child = outline = new Box { RelativeSizeAxes = Axes.Both, Colour = OffbeatColours.INK },
                },
                label = new SpriteText
                {
                    Text = text,
                    Margin = new MarginPadding { Horizontal = 16, Vertical = 8 },
                    Font = OffbeatFont.Sans(OffbeatFont.BODY, FontWeight.Medium),
                    Colour = primary ? OffbeatColours.SIGNAL : OffbeatColours.PAPER,
                },
            };
        }

        public string Text
        {
            get => label.Text.ToString();
            set => label.Text = value;
        }

        protected override void LoadComplete()
        {
            base.LoadComplete();
            Enabled.BindValueChanged(e => label.FadeColour(e.NewValue ? (primary ? OffbeatColours.SIGNAL : OffbeatColours.PAPER) : OffbeatColours.MUTED, 80), true);
        }

        protected override bool OnHover(HoverEvent e)
        {
            if (Enabled.Value)
                outline.FadeColour(OffbeatColours.SURFACE, 80);
            return base.OnHover(e);
        }

        protected override void OnHoverLost(HoverLostEvent e)
        {
            outline.FadeColour(OffbeatColours.INK, 80);
            base.OnHoverLost(e);
        }
    }
}
