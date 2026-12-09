using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Graphics.Sprites;

namespace Offbeat.Game.Graphics
{
    /// <summary>
    /// Settings laid out as a form: each label in a fixed column on the left, its control to the right, every row on the
    /// same 32 px control height so labels line up with what they name.
    /// </summary>
    public static class Field
    {
        public const float LABEL_WIDTH = 160;

        /// <summary>Space between rows in a group.</summary>
        public const float ROW_SPACING = 8;

        /// <summary>One label and its control.</summary>
        public static FillFlowContainer Row(string label, Drawable control) => new FillFlowContainer
        {
            AutoSizeAxes = Axes.Both,
            Direction = FillDirection.Horizontal,
            Children = new[]
            {
                new Container
                {
                    Width = LABEL_WIDTH,
                    Height = OffbeatButton.HEIGHT,
                    Child = new SpriteText
                    {
                        Text = label,
                        Anchor = Anchor.CentreLeft,
                        Origin = Anchor.CentreLeft,
                        Font = OffbeatFont.Sans(OffbeatFont.BODY),
                        Colour = OffbeatColours.MUTED,
                    },
                },
                control,
            },
        };

        /// <summary>Rows stacked at <see cref="ROW_SPACING"/>.</summary>
        public static FillFlowContainer Group(params Drawable[] rows) => new FillFlowContainer
        {
            AutoSizeAxes = Axes.Both,
            Direction = FillDirection.Vertical,
            Spacing = new osuTK.Vector2(0, ROW_SPACING),
            Children = rows,
        };
    }
}
