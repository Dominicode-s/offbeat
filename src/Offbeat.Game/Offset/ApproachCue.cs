using System;
using Offbeat.Game.Graphics;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Graphics.Shapes;
using osuTK;

namespace Offbeat.Game.Offset
{
    /// <summary>
    /// The visual cue: a ring that closes onto a fixed target ring exactly at each beat, so the player can anticipate the
    /// beat (as with osu!'s approach circles) rather than react to a flash. After the beat it rests on the target and fades.
    /// Positioned by <see cref="Show"/> each frame, from the audio clock's beat times.
    /// </summary>
    public partial class ApproachCue : CompositeDrawable
    {
        /// <summary>Longest time a ring takes to close in. Shorter at fast tempos, so each ring starts fully open.</summary>
        public const double MAX_PREEMPT_MS = 600;

        /// <summary>How long a ring rests on the target after its beat, fading out.</summary>
        public const double HOLD_MS = 120;

        private const float target_size = 96;
        private const float start_scale = 3;

        private readonly CircularContainer approach, landed;
        private double preemptMs = MAX_PREEMPT_MS;

        public ApproachCue()
        {
            Size = new Vector2(target_size);
            Anchor = Anchor.Centre;
            Origin = Anchor.Centre;

            InternalChildren = new Drawable[]
            {
                ring(OffbeatColours.RULE),
                landed = ring(OffbeatColours.PAPER),
                approach = ring(OffbeatColours.PAPER),
            };

            landed.Alpha = 0;
            approach.Alpha = 0;
        }

        /// <summary>Sets the tempo: rings close in over at most 90% of a beat.</summary>
        public void SetBeatInterval(double intervalMs) => preemptMs = Math.Min(MAX_PREEMPT_MS, intervalMs * 0.9);

        /// <summary>The current approach time (for tests).</summary>
        public double PreemptMs => preemptMs;

        /// <summary>
        /// Draws the cue for the next beat, <paramref name="msUntilNext"/> away, and the previous one,
        /// <paramref name="msSincePrevious"/> ago.
        /// </summary>
        public void Show(double msUntilNext, double msSincePrevious)
        {
            if (msUntilNext >= 0 && msUntilNext <= preemptMs)
            {
                float progress = (float)(1 - msUntilNext / preemptMs); // 0 → 1 as the beat arrives
                approach.Alpha = Math.Min(1, progress / 0.15f);
                approach.Scale = new Vector2(start_scale - (start_scale - 1) * progress);
            }
            else
            {
                approach.Alpha = 0;
            }

            landed.Alpha = msSincePrevious >= 0 && msSincePrevious < HOLD_MS ? (float)(1 - msSincePrevious / HOLD_MS) : 0;
        }

        /// <summary>Hides everything (e.g. while the audio clock isn't ready).</summary>
        public void Clear() => approach.Alpha = landed.Alpha = 0;

        /// <summary>The approaching ring (for tests).</summary>
        public Drawable ApproachRing => approach;

        /// <summary>The ring resting on the target after a beat (for tests).</summary>
        public Drawable LandedRing => landed;

        private static CircularContainer ring(osuTK.Graphics.Color4 colour) => new CircularContainer
        {
            RelativeSizeAxes = Axes.Both,
            Anchor = Anchor.Centre,
            Origin = Anchor.Centre,
            Masking = true,
            BorderThickness = 2,
            BorderColour = colour,
            Child = new Box { RelativeSizeAxes = Axes.Both, Alpha = 0, AlwaysPresent = true },
        };
    }
}
