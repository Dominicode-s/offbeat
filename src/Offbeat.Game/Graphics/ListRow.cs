using System;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Graphics.Shapes;
using osu.Framework.Graphics.Sprites;
using osu.Framework.Input.Events;

namespace Offbeat.Game.Graphics
{
    /// <summary>
    /// One clickable line of a list (recent runs, plans, drills): its text on a hairline, the whole row a target. Lines, not
    /// cards, per docs/design.md. The text sits on the content's left edge; the hover shade reaches a little past it.
    /// </summary>
    public partial class ListRow : ClickableContainer
    {
        public const float HEIGHT = 36;
        private const float bleed = 8;

        private readonly Box shade;
        private readonly SpriteText label;
        private bool selected;

        public ListRow(string text, Action action)
        {
            Action = action;
            RelativeSizeAxes = Axes.X;
            Height = HEIGHT;

            Children = new Drawable[]
            {
                shade = new Box
                {
                    RelativeSizeAxes = Axes.Y,
                    X = -bleed,
                    Colour = OffbeatColours.SURFACE,
                    Alpha = 0,
                },
                label = new SpriteText
                {
                    Text = text,
                    Anchor = Anchor.CentreLeft,
                    Origin = Anchor.CentreLeft,
                    Font = OffbeatFont.Sans(OffbeatFont.BODY),
                    Colour = OffbeatColours.PAPER,
                },
                new Box
                {
                    RelativeSizeAxes = Axes.X,
                    Height = 1,
                    Anchor = Anchor.BottomLeft,
                    Origin = Anchor.BottomLeft,
                    Colour = OffbeatColours.RULE,
                },
            };
        }

        public string Text => label.Text.ToString();

        /// <summary>Marks the row as the one chosen: medium weight, so it reads without another accent.</summary>
        public bool Selected
        {
            get => selected;
            set
            {
                selected = value;
                label.Font = OffbeatFont.Sans(OffbeatFont.BODY, value ? FontWeight.Medium : FontWeight.Regular);
                // A fade, not a set: it replaces a hover-off fade still running, which would otherwise end at 0.
                shade.FadeTo(value || IsHovered ? 1 : 0, 80);
            }
        }

        protected override void Update()
        {
            base.Update();

            // The shade bleeds past the text's left edge, so the text itself stays aligned with everything above it.
            shade.Width = DrawWidth + 2 * bleed;
        }

        protected override bool OnHover(HoverEvent e)
        {
            shade.FadeIn(80);
            return base.OnHover(e);
        }

        protected override void OnHoverLost(HoverLostEvent e)
        {
            if (!selected)
                shade.FadeOut(80);
            base.OnHoverLost(e);
        }
    }
}
