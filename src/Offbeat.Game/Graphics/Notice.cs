using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Graphics.Shapes;
using osuTK.Graphics;

namespace Offbeat.Game.Graphics
{
    /// <summary>
    /// Something the player should act on (test your offset again, the database couldn't open): body text in full ink,
    /// marked by the wordmark's small square. Hidden while empty, like <see cref="Paragraph"/>.
    /// </summary>
    public partial class Notice : CompositeDrawable
    {
        private const float mark = 6, gap = 12;

        private readonly TextFlowContainer flow;
        private string text = string.Empty;

        public Notice(Color4? colour = null)
        {
            Width = Paragraph.MEASURE;
            AutoSizeAxes = Axes.Y;
            Alpha = 0;

            InternalChildren = new Drawable[]
            {
                // Square on the first line's x-height, like the wordmark's.
                new Box { Size = new osuTK.Vector2(mark), Y = 6, Colour = colour ?? OffbeatColours.SIGNAL },
                flow = new TextFlowContainer(t =>
                {
                    t.Font = OffbeatFont.Sans(OffbeatFont.BODY);
                    t.Colour = OffbeatColours.PAPER;
                })
                {
                    RelativeSizeAxes = Axes.X,
                    AutoSizeAxes = Axes.Y,
                    LineSpacing = Paragraph.LINE_SPACING,
                    Padding = new MarginPadding { Left = mark + gap },
                },
            };
        }

        /// <summary>The text shown; empty hides it.</summary>
        public string Text
        {
            get => text;
            set
            {
                value ??= string.Empty;
                if (value == text)
                    return;

                text = value;
                flow.Text = value;
                Alpha = value.Length == 0 ? 0 : 1;
            }
        }
    }
}
