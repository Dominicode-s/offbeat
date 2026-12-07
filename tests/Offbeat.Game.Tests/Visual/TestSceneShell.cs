using System.Linq;
using NUnit.Framework;
using Offbeat.Core.Input;
using Offbeat.Game.Audio;
using Offbeat.Game.Input;
using Offbeat.Game.Screens;
using Offbeat.Game.Shell;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Testing;

namespace Offbeat.Game.Tests.Visual
{
    [TestFixture]
    public partial class TestSceneShell : OffbeatTestScene
    {
        private OffbeatShell shell = null!;

        [SetUpSteps]
        public void SetUpSteps()
        {
            AddStep("create shell", () =>
            {
                shell = new OffbeatShell();
                shell.AddDestination("Home", () => new HomeScreen());
                shell.AddDestination("Timing", () => new TimingScreen());

                Child = new TestDependencies(
                    (typeof(TimedInputPump), new TimedInputPump(NullTimedInputSource.INSTANCE)),
                    (typeof(MetronomeHost), new MetronomeHost()))
                {
                    RelativeSizeAxes = Axes.Both,
                    Child = shell,
                };
            });
            AddStep("open home", () => shell.Navigate(0));
            AddUntilStep("home is current", () => shell.CurrentScreen is HomeScreen);
        }

        [Test]
        public void TestNavigateByClicking()
        {
            AddStep("click Timing", () =>
            {
                InputManager.MoveMouseTo(shell.Rail.Items.Single(i => i.Title == "Timing"));
                InputManager.Click(osuTK.Input.MouseButton.Left);
            });
            AddUntilStep("timing is current", () => shell.CurrentScreen is TimingScreen);
            AddAssert("rail marks Timing", () => shell.Rail.Items.Single(i => i.Current).Title == "Timing");

            AddStep("click Home", () =>
            {
                InputManager.MoveMouseTo(shell.Rail.Items.Single(i => i.Title == "Home"));
                InputManager.Click(osuTK.Input.MouseButton.Left);
            });
            AddUntilStep("home is current again", () => shell.CurrentScreen is HomeScreen);
            AddAssert("rail marks Home", () => shell.Rail.Items.Single(i => i.Current).Title == "Home");
        }

        [Test]
        public void TestReselectingCurrentDoesNothing()
        {
            OffbeatScreen? before = null;
            AddStep("remember screen", () => before = shell.CurrentScreen);
            AddStep("navigate to Home again", () => shell.Navigate(0));
            AddAssert("same screen instance", () => shell.CurrentScreen == before);
        }
    }
}
