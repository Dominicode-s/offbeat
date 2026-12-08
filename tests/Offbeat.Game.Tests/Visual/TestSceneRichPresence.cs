using System.Collections.Generic;
using NUnit.Framework;
using Offbeat.Core.Input;
using Offbeat.Game.Audio;
using Offbeat.Game.Input;
using Offbeat.Game.Presence;
using Offbeat.Game.Screens;
using Offbeat.Game.Shell;
using Offbeat.Game.Store;
using Offbeat.Game.Tests.Store;
using osu.Framework.Graphics;
using osu.Framework.Testing;

namespace Offbeat.Game.Tests.Visual
{
    [TestFixture]
    public partial class TestSceneRichPresence : OffbeatTestScene
    {
        private TempDatabase? temp;
        private OffbeatShell shell = null!;
        private RichPresence presence = null!;
        private readonly List<PresenceActivity?> shown = new List<PresenceActivity?>();

        [SetUpSteps]
        public void SetUpSteps()
        {
            AddStep("set up", () =>
            {
                temp?.Dispose();
                temp = new TempDatabase();
                shown.Clear();
                shell = new OffbeatShell();
                shell.AddDestination("Home", () => new HomeScreen());
                shell.AddDestination("Timing", () => new TimingScreen());
                presence = new RichPresence(new Sink(shown)) { Shell = shell };

                Child = new TestDependencies(
                    (typeof(LocalDatabase), temp.Database),
                    (typeof(TimedInputPump), new TimedInputPump(NullTimedInputSource.INSTANCE)),
                    (typeof(MetronomeHost), new MetronomeHost()))
                {
                    RelativeSizeAxes = Axes.Both,
                    Children = new Drawable[] { presence, shell },
                };
            });
            AddStep("home", () => shell.Navigate(0));
        }

        [Test]
        public void TestOffUnlessChosen()
        {
            AddUntilStep("cleared, once", () => shown.Count == 1 && shown[0] == null);
            AddWaitStep("a while", 5);
            AddAssert("nothing more sent", () => shown.Count == 1);
        }

        [Test]
        public void TestWhereYouAreAndWhatYoureTraining()
        {
            AddStep("turn it on", () => presence.Enabled = true);
            AddUntilStep("in the menus", () => presence.Current?.Details == "In the menus");
            AddStep("open Timing", () => shell.Navigate(1));
            AddUntilStep("looking at it", () => presence.Current?.Details == "Looking at Timing");
            AddStep("a drill starts", () => presence.Training("Stream · 200 BPM", "Ranked"));
            AddUntilStep("training", () => presence.Current is { Details: "Training: Stream · 200 BPM", State: "Ranked" });
            AddStep("it ends", () => presence.Stopped());
            AddUntilStep("back to the screen", () => presence.Current?.Details == "Looking at Timing");
            AddStep("training again, then leave", () =>
            {
                presence.Training("Burst");
                shell.Navigate(0);
            });
            AddUntilStep("a new screen ends it", () => presence.Current?.Details == "In the menus");
            AddStep("turn it off", () => presence.Enabled = false);
            AddUntilStep("cleared", () => presence.Current == null && shown[^1] == null);
        }

        [Test]
        public void TestLongTextClipped()
        {
            AddStep("turn it on, a long drill", () =>
            {
                presence.Enabled = true;
                presence.Training(new string('x', 300));
            });
            AddUntilStep("128 at most", () => presence.Current?.Details.Length == 128);
        }

        [TearDownSteps]
        public void TearDownSteps() => AddStep("clean up", () =>
        {
            Child = new osu.Framework.Graphics.Containers.Container();
            temp?.Dispose();
            temp = null;
        });

        private sealed class Sink : IPresenceSink
        {
            private readonly List<PresenceActivity?> shown;

            public Sink(List<PresenceActivity?> shown)
            {
                this.shown = shown;
            }

            public void Show(PresenceActivity? activity) => shown.Add(activity);
        }
    }
}
