using System.Linq;
using NUnit.Framework;
using Offbeat.Core.Input;
using Offbeat.Game.Audio;
using Offbeat.Game.Input;
using Offbeat.Game.Screens;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Sprites;
using osu.Framework.Screens;
using osu.Framework.Testing;

namespace Offbeat.Game.Tests.Visual
{
    [TestFixture]
    public partial class TestSceneHardware : OffbeatTestScene
    {
        private const long ms = 1_000_000;
        private HardwareScreen screen = null!;

        [SetUpSteps]
        public void SetUpSteps()
        {
            AddStep("show", () => Child = new TestDependencies(
                (typeof(TimedInputPump), new TimedInputPump(NullTimedInputSource.INSTANCE)),
                (typeof(MetronomeHost), new MetronomeHost()))
            {
                RelativeSizeAxes = Axes.Both,
                Child = new ScreenStack(screen = new HardwareScreen()) { RelativeSizeAxes = Axes.Both },
            });
            AddUntilStep("loaded", () => screen.IsLoaded);
        }

        [Test]
        public void TestKeysChatterAndPolling()
        {
            AddAssert("nothing yet", () => text().Contains("Nothing pressed yet."));
            AddStep("clean presses of Z on a 1000 Hz keyboard, and one bounce of X", () =>
            {
                for (int i = 0; i < 40; i++)
                {
                    long t = 1_000 * ms + i * 151 * ms;
                    screen.Receive(new TimedInputEvent(t, 7, InputKind.KeyDown, 0x5A, 0x2C));
                    screen.Receive(new TimedInputEvent(t + 45 * ms, 7, InputKind.KeyUp, 0x5A, 0x2C));
                }

                screen.Receive(new TimedInputEvent(9_000 * ms, 7, InputKind.KeyDown, 0x58, 0x2D));
                screen.Receive(new TimedInputEvent(9_040 * ms, 7, InputKind.KeyUp, 0x58, 0x2D));
                screen.Receive(new TimedInputEvent(9_042 * ms, 7, InputKind.KeyDown, 0x58, 0x2D));
                screen.Receive(new TimedInputEvent(9_060 * ms, 7, InputKind.KeyUp, 0x58, 0x2D));
            });
            AddUntilStep("Z clean", () => text().Contains("Z: 40 presses, no chatter, quickest re-press 106.0 ms"));
            AddUntilStep("X chattered", () => text().Contains("X: 2 presses, chatter on 1 of 2 presses, quickest re-press 2.0 ms"));
            AddUntilStep("polled at 1000 Hz", () => text().Contains("Keyboard · polling about 1000 Hz"));
            AddStep("clear", () => screen.ChildrenOfType<Graphics.OffbeatButton>().First(b => b.Text == "Clear").TriggerClick());
            AddUntilStep("cleared", () => text().Contains("Nothing pressed yet."));
        }

        [Test]
        public void TestRollover()
        {
            AddStep("hold A S D, let go of S", () =>
            {
                foreach (ushort code in new ushort[] { 0x41, 0x53, 0x44 })
                    screen.Receive(new TimedInputEvent(0, 1, InputKind.KeyDown, code, 0));
                screen.Receive(new TimedInputEvent(1, 1, InputKind.KeyUp, 0x53, 0));
            });
            AddUntilStep("shown", () => text().Contains("Held now: A D") && text().Contains("Most at once: 3 (A S D)"));
        }

        [Test]
        public void TestComparisonNeedsPreciseInput()
        {
            AddStep("start", () => screen.ChildrenOfType<Graphics.OffbeatButton>().First(b => b.Text == "Start").TriggerClick());
            AddAssert("not without precise input", () => !screen.Comparing && screen.ComparisonStatus.Contains("Precise input isn't available"));
        }

        private string text() => string.Join(" | ", screen.ChildrenOfType<SpriteText>().Where(t => t.IsPresent).Select(t => t.Text.ToString())
                                                          .Concat(screen.KeyLines).Concat(screen.ComparisonLines));
    }
}
