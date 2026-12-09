using System.Linq;
using NUnit.Framework;
using Offbeat.Core.Input;
using Offbeat.Core.Scoring;
using Offbeat.Game.Audio;
using Offbeat.Game.Graphics;
using Offbeat.Game.Input;
using Offbeat.Game.Screens;
using Offbeat.Game.Store;
using Offbeat.Game.Tests.Store;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Sprites;
using osu.Framework.Screens;
using osu.Framework.Testing;

namespace Offbeat.Game.Tests.Visual
{
    /// <summary>Home: the way in to each part, and what it shows once there's something to show.</summary>
    [TestFixture]
    public partial class TestSceneHome : OffbeatTestScene
    {
        private TempDatabase? temp;
        private ProfileStore profiles = null!;
        private HomeScreen screen = null!;

        [SetUpSteps]
        public void SetUpSteps()
        {
            AddStep("fresh database", () =>
            {
                temp?.Dispose();
                temp = new TempDatabase();
                profiles = new ProfileStore(temp.Database);
            });
        }

        [Test]
        public void TestNothingYet()
        {
            show();
            AddAssert("offers the offset test", () => button("Find your offset")?.IsPresent == true);
            AddAssert("offers a plan", () => button("Pick a plan")?.IsPresent == true);
            AddAssert("offers a drill", () => button("Play a drill")?.IsPresent == true);
            AddAssert("no streak yet", () => text().Contains("| 0 days |"));
        }

        [Test]
        public void TestShowsTheOffset()
        {
            AddStep("measure", () => profiles.Save(profiles.Current(), TempDatabase.Finished(OffsetTestMode.Audio, 20), new AudioDeviceIdentity("{a}", "Headphones")));
            show();

            // 20 ms late, less osu!'s 15 ms Windows correction: −35 ms to set.
            AddAssert("the offset to set", () => text().Contains("| −35 ms |"));
            AddAssert("where it was measured", () => screen.ChildrenOfType<Paragraph>().Any(p => p.Text.EndsWith(" on Headphones.", System.StringComparison.Ordinal)));
            AddAssert("offers a re-test", () => button("Test again")?.IsPresent == true);
        }

        private void show()
        {
            AddStep("show home", () =>
            {
                Child = new TestDependencies(
                    (typeof(TimedInputPump), new TimedInputPump(NullTimedInputSource.INSTANCE)),
                    (typeof(MetronomeHost), new MetronomeHost()),
                    (typeof(ProfileStore), profiles))
                {
                    RelativeSizeAxes = Axes.Both,
                    Child = new ScreenStack(screen = new HomeScreen()) { RelativeSizeAxes = Axes.Both },
                };
            });
            AddUntilStep("loaded", () => screen.IsLoaded);
        }

        private OffbeatButton? button(string text) => screen.ChildrenOfType<OffbeatButton>().FirstOrDefault(b => b.Text == text);

        private string text() => "| " + string.Join(" | ", screen.ChildrenOfType<SpriteText>().Where(t => t.IsPresent).Select(t => t.Text.ToString())) + " |";

        protected override void Dispose(bool isDisposing)
        {
            base.Dispose(isDisposing);
            temp?.Dispose();
        }
    }
}
