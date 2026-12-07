using Offbeat.Game.Graphics;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Graphics.Shapes;
using osuTK;

namespace Offbeat.Game.Offset
{
    /// <summary>
    /// The visual cue: a ring that closes onto a fixed target ring exactly at each beat, so the player can anticipate the
    /// beat (as with osu!'s approach circles) rather than react to a flash. Positioned by <see cref="Show"/> each frame.
    /// </summary>
    public partial class ApproachCue : CompositeDrawable
    {
        /// <summary>How long before its beat a ring starts closing in.</summary>
        public const double PREEMPT_MS = 600;

        private const float target_size = 96;
        private const float start_scale = 3;

        private readonly CircularContainer approach;

        public ApproachCue()
        {
            Size = new Vector2(target_size);
            Anchor = Anchor.Centre;
            Origin = Anchor.Centre;

            InternalChildren = new Drawable[]
            {
                ring(OffbeatColours.RULE, 2),
                approach = ring(OffbeatColours.PAPER, 2),
            };
        }

        /// <summary>
        /// Positions the approach ring for the next beat, <paramref name="msUntilBeat"/> away (negative once it's passed).
        /// </summary>
        public void Show(double msUntilBeat)
        {
            if (msUntilBeat < 0 || msUntilBeat > PREEMPT_MS)
            {
                approach.Alpha = 0;
                return;
            }

            float progress = (float)(1 - msUntilBeat / PREEMPT_MS); // 0 → 1 as the beat arrives
            approach.Alpha = progress < 0.15f ? progress / 0.15f : 1;
            approach.Scale = new Vector2(start_scale - (start_scale - 1) * progress);
        }

        private static CircularContainer ring(osuTK.Graphics.Color4 colour, float thickness) => new CircularContainer
        {
            RelativeSizeAxes = Axes.Both,
            Anchor = Anchor.Centre,
            Origin = Anchor.Centre,
            Masking = true,
            BorderThickness = thickness,
            BorderColour = colour,
            Child = new Box { RelativeSizeAxes = Axes.Both, Alpha = 0, AlwaysPresent = true },
        };
    }
}
