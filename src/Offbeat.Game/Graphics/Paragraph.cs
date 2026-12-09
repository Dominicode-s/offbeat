using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osuTK.Graphics;

namespace Offbeat.Game.Graphics
{
    /// <summary>
    /// Running text, wrapped at a readable measure (<see cref="MEASURE"/>). Hidden while empty, so a note with nothing to say
    /// takes no room in a flow.
    /// </summary>
    public partial class Paragraph : TextFlowContainer
    {
        /// <summary>The widest a line of body text runs: about 90 characters.</summary>
        public const float MEASURE = 640;

        private string text = string.Empty;

        public Paragraph(float size = OffbeatFont.BODY, Color4? colour = null)
            : base(t =>
            {
                t.Font = OffbeatFont.Sans(size);
                t.Colour = colour ?? OffbeatColours.MUTED;
            })
        {
            Width = MEASURE;
            AutoSizeAxes = Axes.Y;
            Alpha = 0;
        }

        /// <summary>The text shown; empty hides it.</summary>
        public new string Text
        {
            get => text;
            set
            {
                value ??= string.Empty;
                if (value == text)
                    return;

                text = value;
                base.Text = value;
                Alpha = value.Length == 0 ? 0 : 1;
            }
        }
    }
}
