using osu.Framework.Graphics;
using osu.Framework.Graphics.Sprites;
using osu.Framework.Graphics.UserInterface;

namespace Offbeat.Game.Graphics
{
    /// <summary>A plain text box in the house style: surface fill, hairline border, sans text.</summary>
    public partial class OffbeatTextBox : BasicTextBox
    {
        public OffbeatTextBox()
        {
            BackgroundUnfocused = OffbeatColours.SURFACE;
            BackgroundFocused = OffbeatColours.SURFACE;
            BackgroundCommit = OffbeatColours.SURFACE;
            Masking = true;
            BorderThickness = 1;
            BorderColour = OffbeatColours.EDGE;
            CornerRadius = 2;
            Height = OffbeatButton.HEIGHT;

            // Otherwise the framework sizes text (and the placeholder) to the box's height.
            FontSize = OffbeatFont.BODY;
        }

        protected override SpriteText CreatePlaceholder() => new SpriteText
        {
            Font = OffbeatFont.Sans(OffbeatFont.BODY),
            Colour = OffbeatColours.MUTED,
            Anchor = Anchor.CentreLeft,
            Origin = Anchor.CentreLeft,
            X = 10,
        };

        protected override Drawable GetDrawableCharacter(char c) => new SpriteText
        {
            Text = c.ToString(),
            Font = OffbeatFont.Sans(OffbeatFont.BODY),
            Colour = OffbeatColours.PAPER,
        };
    }
}
