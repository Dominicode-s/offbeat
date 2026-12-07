using osu.Framework.Allocation;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Shapes;
using osu.Framework.Graphics.Sprites;
using osu.Framework.Screens;
using osuTK.Graphics;

namespace Offbeat.Game
{
    /// <summary>
    /// Placeholder home screen until the shell and theme land (#5).
    /// </summary>
    public partial class MainScreen : Screen
    {
        [BackgroundDependencyLoader]
        private void load()
        {
            InternalChildren = new Drawable[]
            {
                new Box
                {
                    Colour = new Color4(0x13, 0x12, 0x11, 0xff),
                    RelativeSizeAxes = Axes.Both,
                },
                new SpriteText
                {
                    Position = new osuTK.Vector2(48),
                    Text = "Offbeat",
                    Colour = new Color4(0xec, 0xe6, 0xdc, 0xff),
                    Font = FontUsage.Default.With(size: 28),
                },
            };
        }
    }
}
