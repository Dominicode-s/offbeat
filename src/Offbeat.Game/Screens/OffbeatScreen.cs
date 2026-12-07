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

        /// <summary>Scrolls <see cref="Body"/>. Public for tests.</summary>
        public OffbeatScrollContainer Scroll { get; }

        protected OffbeatScreen()
        {
            InternalChild = new Container
            {
                RelativeSizeAxes = Axes.Both,
                Padding = new MarginPadding(MARGIN),
                Children = new Drawable[]
                {
                    new SpriteText
                    {
                        Text = Title,
                        Font = OffbeatFont.Sans(OffbeatFont.TITLE, FontWeight.Medium),
                        Colour = OffbeatColours.PAPER,
                    },
                    // The body scrolls rather than running off the window when it's taller (e.g. results with many notes).
                    new Container
                    {
                        RelativeSizeAxes = Axes.Both,
                        Padding = new MarginPadding { Top = OffbeatFont.TITLE + 32 },
                        Child = Scroll = new OffbeatScrollContainer
                        {
                            RelativeSizeAxes = Axes.Both,
                            ScrollbarOverlapsContent = false,
                            Child = Body = new Container
                            {
                                RelativeSizeAxes = Axes.X,
                                AutoSizeAxes = Axes.Y,
                            },
                        },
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
