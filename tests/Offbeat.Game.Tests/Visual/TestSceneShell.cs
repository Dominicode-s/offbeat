using System.Linq;
using NUnit.Framework;
using Offbeat.Core.Input;
using Offbeat.Game.Audio;
using Offbeat.Game.Input;
using Offbeat.Game.Screens;
using Offbeat.Game.Shell;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Screens;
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
            AddUntilStep("home is shown", () => shown<HomeScreen>());
        }

        [Test]
        public void TestNavigateByClicking()
        {
            AddStep("click Timing", () =>
            {
                InputManager.MoveMouseTo(shell.Rail.Items.Single(i => i.Title == "Timing"));
                InputManager.Click(osuTK.Input.MouseButton.Left);
            });
            AddUntilStep("timing is shown", () => shown<TimingScreen>());
            AddAssert("rail marks Timing", () => shell.Rail.Items.Single(i => i.Current).Title == "Timing");

            AddStep("click Home", () =>
            {
                InputManager.MoveMouseTo(shell.Rail.Items.Single(i => i.Title == "Home"));
                InputManager.Click(osuTK.Input.MouseButton.Left);
            });
            AddUntilStep("home is shown again", () => shown<HomeScreen>());
            AddAssert("rail marks Home", () => shell.Rail.Items.Single(i => i.Current).Title == "Home");
        }

        [Test]
        public void TestRapidNavigationEndsOnTheLastChoice()
        {
            AddStep("navigate twice in one frame", () =>
            {
                shell.Navigate(1);
                shell.Navigate(0);
            });
            AddUntilStep("home is shown", () => shown<HomeScreen>());
            AddAssert("rail marks Home", () => shell.Rail.Items.Single(i => i.Current).Title == "Home");

            AddStep("navigate three times in one frame", () =>
            {
                shell.Navigate(1);
                shell.Navigate(0);
                shell.Navigate(1);
            });
            AddUntilStep("timing is shown", () => shown<TimingScreen>());
        }

        [Test]
        public void TestScreenThatExitsItselfCanBeReopened()
        {
            AddStep("home exits itself", () => shell.CurrentScreen!.Exit());
            AddUntilStep("nothing current", () => shell.CurrentScreen == null);
            AddStep("open home", () => shell.Navigate(0));
            AddUntilStep("home is shown", () => shown<HomeScreen>());
        }

        [Test]
        public void TestRepeatedNavigationKeepsOneScreen()
        {
            AddRepeatStep("alternate", () => shell.Navigate(shell.CurrentScreen is HomeScreen ? 1 : 0), 6);
            AddUntilStep("settled", () => shell.CurrentScreen?.IsLoaded == true);
            AddStep("reselect", () => shell.Navigate(shell.CurrentScreen is HomeScreen ? 0 : 1));
            AddAssert("one screen in the stack", () => shell.CurrentScreen!.GetParentScreen() == null);
        }

        [Test]
        public void TestInputLockBlocksNavigation()
        {
            AddStep("lock", () => shell.InputLocked = true);
            AddStep("click Timing", () =>
            {
                InputManager.MoveMouseTo(shell.Rail.Items.Single(i => i.Title == "Timing"));
                InputManager.Click(osuTK.Input.MouseButton.Left);
            });
            AddWaitStep("let it settle", 5);
            AddAssert("still on home", () => shell.CurrentScreen is HomeScreen);
            AddStep("unlock and click", () =>
            {
                shell.InputLocked = false;
                InputManager.Click(osuTK.Input.MouseButton.Left);
            });
            AddUntilStep("timing is shown", () => shown<TimingScreen>());
        }

        [Test]
        public void TestReselectingCurrentDoesNothing()
        {
            OffbeatScreen? before = null;
            AddStep("remember screen", () => before = shell.CurrentScreen);
            AddStep("navigate to Home again", () => shell.Navigate(0));
            AddAssert("same screen instance", () => shell.CurrentScreen == before);
        }

        /// <summary>The given screen is current, loaded and visible: what the user actually sees.</summary>
        private bool shown<T>() where T : OffbeatScreen => shell.CurrentScreen is T screen && screen.IsLoaded && screen.IsCurrentScreen() && screen.Alpha > 0;
    }
}
