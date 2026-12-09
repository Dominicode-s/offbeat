using osu.Framework.Graphics.Sprites;

namespace Offbeat.Game.Graphics
{
    public enum FontWeight
    {
        Regular,
        Medium,
        SemiBold,
    }

    /// <summary>The type scale and families from docs/design.md.</summary>
    public static class OffbeatFont
    {
        public const string SANS_FAMILY = "OffbeatSans";
        public const string MONO_FAMILY = "OffbeatMono";

        // Type scale.
        public const float LABEL = 12;
        public const float BODY = 14;
        public const float LEAD = 18;
        public const float TITLE = 28;
        public const float FIGURE = 56;

        /// <summary>The wordmark only (docs/design.md lists it as the one exception to the scale).</summary>
        public const float WORDMARK = 22;

        /// <summary>UI text.</summary>
        public static FontUsage Sans(float size = BODY, FontWeight weight = FontWeight.Regular) => new FontUsage(SANS_FAMILY, size, weight.ToString());

        /// <summary>
        /// Numbers that change (timings, UR, BPM, counters): the face is monospaced, so digits don't jitter. Not the framework's
        /// fixed-width mode, which spaces every character by a reference letter narrower than the bolder digits and overlaps them.
        /// </summary>
        public static FontUsage Mono(float size = BODY, FontWeight weight = FontWeight.Regular) => new FontUsage(MONO_FAMILY, size, weight.ToString());
    }
}
