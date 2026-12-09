using osu.Framework.Extensions.Color4Extensions;
using osuTK.Graphics;

namespace Offbeat.Game.Graphics
{
    /// <summary>The colour tokens from docs/design.md. Use these instead of literal colours.</summary>
    public static class OffbeatColours
    {
        /// <summary>Window background: warm near-black.</summary>
        public static readonly Color4 INK = Color4Extensions.FromHex("131211");

        /// <summary>Raised areas: play field, inputs.</summary>
        public static readonly Color4 SURFACE = Color4Extensions.FromHex("1B1A18");

        /// <summary>Hairlines, dividers, inactive bars.</summary>
        public static readonly Color4 RULE = Color4Extensions.FromHex("2E2C29");

        /// <summary>Outlines of controls (buttons, steppers, text boxes): a step brighter than a rule, so they read as controls.</summary>
        public static readonly Color4 EDGE = Color4Extensions.FromHex("47433D");

        /// <summary>Secondary text, labels, axes.</summary>
        public static readonly Color4 MUTED = Color4Extensions.FromHex("8C867C");

        /// <summary>Primary text.</summary>
        public static readonly Color4 PAPER = Color4Extensions.FromHex("ECE6DC");

        /// <summary>The one accent: focus, selection, the primary result. Use sparingly.</summary>
        public static readonly Color4 SIGNAL = Color4Extensions.FromHex("F2CC4B");

        // Hit judgements: Okabe–Ito palette, distinct under common colour blindness.
        public static readonly Color4 HIT_300 = Color4Extensions.FromHex("56B4E9");
        public static readonly Color4 HIT_100 = Color4Extensions.FromHex("009E73");
        public static readonly Color4 HIT_50 = Color4Extensions.FromHex("E69F00");
        public static readonly Color4 MISS = Color4Extensions.FromHex("D55E00");
    }
}
