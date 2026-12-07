using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Graphics.Sprites;

namespace Offbeat.Game.Graphics
{
    /// <summary>A label above a value, per docs/design.md. Values use the mono face so changing digits don't jitter.</summary>
    public partial class Stat : FillFlowContainer
    {
        private readonly SpriteText value;

        public Stat(string label, float valueSize = OffbeatFont.LEAD)
        {
            AutoSizeAxes = Axes.Both;
            Direction = FillDirection.Vertical;
            Spacing = new osuTK.Vector2(0, 4);

            Children = new Drawable[]
            {
                new SpriteText
                {
                    Text = label,
                    Font = OffbeatFont.Sans(OffbeatFont.LABEL),
                    Colour = OffbeatColours.MUTED,
                },
                value = new SpriteText
                {
                    Text = "–",
                    Font = OffbeatFont.Mono(valueSize),
                    Colour = OffbeatColours.PAPER,
                },
            };
        }

        public string Value
        {
            get => value.Text.ToString();
            set => this.value.Text = value;
        }

        /// <summary>Highlights the value with the accent colour (the one primary result on a screen).</summary>
        public bool Highlighted
        {
            set => this.value.Colour = value ? OffbeatColours.SIGNAL : OffbeatColours.PAPER;
        }
    }
}
