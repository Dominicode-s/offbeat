using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Graphics.Shapes;
using osuTK;

namespace Offbeat.Game.Graphics
{
    /// <summary>A vertical scroll container with a thin scrollbar in the house colours.</summary>
    public partial class OffbeatScrollContainer : ScrollContainer<Drawable>
    {
        public OffbeatScrollContainer()
            : base(Direction.Vertical)
        {
        }

        protected override ScrollbarContainer CreateScrollbar(Direction direction) => new HouseScrollbar(direction);

        private partial class HouseScrollbar : ScrollbarContainer
        {
            private const float thickness = 4;

            public HouseScrollbar(Direction direction)
                : base(direction)
            {
                Masking = true;
                CornerRadius = thickness / 2;
                Child = new Box { RelativeSizeAxes = Axes.Both, Colour = OffbeatColours.RULE };
            }

            public override void ResizeTo(float val, int duration = 0, Easing easing = Easing.None)
            {
                var size = new Vector2(thickness) { [(int)ScrollDirection] = val };
                this.ResizeTo(size, duration, easing);
            }
        }
    }
}
