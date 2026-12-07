using Offbeat.Game.Graphics;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Graphics.Sprites;
using osu.Framework.Screens;

namespace Offbeat.Game.Screens
{
    /// <summary>
    /// A top-level screen: title top-left, content below, on the standard margins. Enters and exits with a short
    /// fade, per docs/design.md (fast, no bounce).
    /// </summary>
    public abstract partial class OffbeatScreen : Screen
    {
        public const float MARGIN = 48;
        public const double TRANSITION_MS = 100;

        /// <summary>Shown in the navigation rail and as the screen's title.</summary>
        public abstract string Title { get; }

        protected Container Body { get; }

        protected OffbeatScreen()
        {
            InternalChild = new FillFlowContainer
            {
                RelativeSizeAxes = Axes.Both,
                Direction = FillDirection.Vertical,
                Padding = new MarginPadding(MARGIN),
                Spacing = new osuTK.Vector2(0, 32),
                Children = new Drawable[]
                {
                    new SpriteText
                    {
                        Text = Title,
                        Font = OffbeatFont.Sans(OffbeatFont.TITLE, FontWeight.Medium),
                        Colour = OffbeatColours.PAPER,
                    },
                    Body = new Container
                    {
                        RelativeSizeAxes = Axes.X,
                        AutoSizeAxes = Axes.Y,
                    },
                },
            };
        }

        public override void OnEntering(ScreenTransitionEvent e)
        {
            base.OnEntering(e);
            this.FadeInFromZero(TRANSITION_MS);
        }

        public override bool OnExiting(ScreenExitEvent e)
        {
            this.FadeOut(TRANSITION_MS);
            return base.OnExiting(e);
        }
    }
}
