using System.Linq;
using NUnit.Framework;
using Offbeat.Core.Input;
using Offbeat.Game.Audio;
using Offbeat.Game.Debug;
using Offbeat.Game.Graphics;
using Offbeat.Game.Input;
using Offbeat.Game.Screens;
using osu.Framework.Graphics;
using osu.Framework.Screens;
using osu.Framework.Testing;

namespace Offbeat.Game.Tests.Visual
{
    [TestFixture]
    public partial class TestSceneTimingScreen : OffbeatTestScene
    {
        private TimingScreen screen = null!;

        [SetUpSteps]
        public void SetUpSteps()
        {
            AddStep("show timing screen", () =>
            {
                Child = new TestDependencies(
                    (typeof(TimedInputPump), new TimedInputPump(NullTimedInputSource.INSTANCE)),
                    (typeof(MetronomeHost), new MetronomeHost()))
                {
                    RelativeSizeAxes = Axes.Both,
                    Child = new ScreenStack(screen = new TimingScreen()) { RelativeSizeAxes = Axes.Both },
                };
            });
            AddUntilStep("loaded", () => screen.IsLoaded);
        }

        [Test]
        public void TestTapTestRefusesWithoutAudioClock()
        {
            // Headless tests have no audio device, so the metronome never becomes ready.
            AddStep("click start", () =>
            {
                InputManager.MoveMouseTo(screen.ChildrenOfType<OffbeatButton>().Single());
                InputManager.Click(osuTK.Input.MouseButton.Left);
            });
            AddAssert("explains", () => screen.ChildrenOfType<TapTestPanel>().Single().StatusText.Contains("isn't ready"));
            AddAssert("not running", () => !screen.ChildrenOfType<TapTestPanel>().Single().IsRunning);
        }

        [Test]
        public void TestShowsUnavailableAudio()
        {
            AddUntilStep("audio unavailable", () => screen.ChildrenOfType<Stat>().Any(s => s.Value == "Unavailable"));
        }
    }
}
