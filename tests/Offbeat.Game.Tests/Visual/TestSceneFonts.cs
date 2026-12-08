using NUnit.Framework;
using Offbeat.Game.Graphics;
using osu.Framework.Allocation;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Graphics.Sprites;
using osu.Framework.IO.Stores;

namespace Offbeat.Game.Tests.Visual
{
    [TestFixture]
    public partial class TestSceneFonts : OffbeatTestScene
    {
        [Resolved]
        private FontStore fonts { get; set; } = null!;

        [TestCase(OffbeatFont.SANS_FAMILY, FontWeight.Regular)]
        [TestCase(OffbeatFont.SANS_FAMILY, FontWeight.Medium)]
        [TestCase(OffbeatFont.SANS_FAMILY, FontWeight.SemiBold)]
        [TestCase(OffbeatFont.MONO_FAMILY, FontWeight.Regular)]
        [TestCase(OffbeatFont.MONO_FAMILY, FontWeight.Medium)]
        [TestCase(OffbeatFont.MONO_FAMILY, FontWeight.SemiBold)]
        public void TestFontLoads(string family, FontWeight weight)
        {
            AddAssert("glyphs available", () => fonts.Get($"{family}-{weight}", 'A') != null && fonts.Get($"{family}-{weight}", '€') != null);
        }

        [Test]
        public void TestTypeScale()
        {
            AddStep("show the scale", () => Child = new FillFlowContainer
            {
                RelativeSizeAxes = Axes.Both,
                Direction = FillDirection.Vertical,
                Padding = new MarginPadding(48),
                Spacing = new osuTK.Vector2(0, 16),
                Children = new Drawable[]
                {
                    new SpriteText { Text = "-12.4 ms", Font = OffbeatFont.Mono(OffbeatFont.FIGURE, FontWeight.SemiBold), Colour = OffbeatColours.SIGNAL },
                    new SpriteText { Text = "Offset", Font = OffbeatFont.Sans(OffbeatFont.TITLE, FontWeight.Medium), Colour = OffbeatColours.PAPER },
                    new SpriteText { Text = "Tap along to the click. The first eight taps are a warm-up.", Font = OffbeatFont.Sans(OffbeatFont.LEAD), Colour = OffbeatColours.MUTED },
                    new SpriteText { Text = "UR 94.2   mean +3.1 ms   180 BPM", Font = OffbeatFont.Mono(OffbeatFont.BODY), Colour = OffbeatColours.PAPER },
                    new SpriteText { Text = "Unstable rate", Font = OffbeatFont.Sans(OffbeatFont.LABEL), Colour = OffbeatColours.MUTED },
                },
            });
        }
    }
}
