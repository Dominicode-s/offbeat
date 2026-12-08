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
    /// <summary>Hardware profiles on the offset screen: results saved to the chosen one, and the re-test reminder.</summary>
    [TestFixture]
    public partial class TestSceneProfiles : OffbeatTestScene
    {
        private static readonly AudioDeviceIdentity headphones = new AudioDeviceIdentity("{a}", "Headphones");
        private static readonly AudioDeviceIdentity speakers = new AudioDeviceIdentity("{b}", "Speakers");

        private TempDatabase? temp;
        private ProfileStore store = null!;
        private AudioOutputMonitor monitor = null!;
        private OffsetScreen screen = null!;

        [SetUpSteps]
        public void SetUpSteps()
        {
            AddStep("show offset screen", () =>
            {
                temp?.Dispose();
                temp = new TempDatabase();
                store = new ProfileStore(temp.Database);
                monitor = new AudioOutputMonitor(poll: false);
                monitor.Current.Value = headphones;

                Child = new TestDependencies(
                    (typeof(TimedInputPump), new TimedInputPump(NullTimedInputSource.INSTANCE)),
                    (typeof(MetronomeHost), new MetronomeHost()),
                    (typeof(ProfileStore), store),
                    (typeof(AudioOutputMonitor), monitor))
                {
                    RelativeSizeAxes = Axes.Both,
                    Children = new Drawable[]
                    {
                        monitor,
                        new ScreenStack(screen = new OffsetScreen()) { RelativeSizeAxes = Axes.Both },
                    },
                };
            });
            AddUntilStep("loaded", () => screen.IsLoaded);
        }

        [Test]
        public void TestResultIsSavedToTheCurrentProfile()
        {
            AddAssert("default profile chosen", () => screen.Picker!.Current!.Name == ProfileStore.DEFAULT_PROFILE_NAME);
            AddStep("finish a test", () => screen.FinishForTest(TempDatabase.Finished(OffsetTestMode.Audio, 20)));
            AddAssert("saved", () => screen.LastSaved?.ProfileId == store.Current().Id);
            AddAssert("with the device", () => screen.LastSaved!.Device == headphones);
            AddAssert("says so", () => text().Contains("Saved to My setup."));
        }

        [Test]
        public void TestHistoryIsNotSavedAgain()
        {
            AddStep("show an old result", () => screen.ShowResults(TempDatabase.Finished(OffsetTestMode.Audio, 20)));
            AddAssert("not saved", () => screen.LastSaved == null && store.LatestAudioResult(store.Current()) == null);
        }

        [Test]
        public void TestNewProfileBecomesCurrent()
        {
            AddStep("create", () => screen.Picker!.Create("Laptop"));
            AddAssert("current", () => screen.Picker!.Current!.Name == "Laptop" && store.Current().Name == "Laptop");
            AddAssert("offered", () => text().Contains("| Laptop |"));
            AddStep("finish a test", () => screen.FinishForTest(TempDatabase.Finished(OffsetTestMode.Audio, 20)));
            AddAssert("saved to it", () => text().Contains("Saved to Laptop."));
        }

        [Test]
        public void TestDuplicateNameIsExplained()
        {
            AddStep("create a duplicate", () => screen.Picker!.Create("my SETUP"));
            AddAssert("explained", () => text().Contains("There's already a profile called \"my SETUP\"."));
            AddAssert("still the default", () => screen.Picker!.Current!.Name == ProfileStore.DEFAULT_PROFILE_NAME);
        }

        [Test]
        public void TestChangingOutputPromptsARetest()
        {
            AddAssert("no reminder before any test", () => !screen.Reminder.IsShown);
            AddStep("finish a test on headphones", () => screen.FinishForTest(TempDatabase.Finished(OffsetTestMode.Audio, 20)));
            AddAssert("no reminder", () => !screen.Reminder.IsShown);

            AddStep("default output becomes the speakers", () => monitor.Current.Value = speakers);
            AddAssert("reminder", () => screen.Reminder.Message?.Contains("measured on Headphones, but Speakers is playing now") == true);

            AddStep("switch to a new profile", () => screen.Picker!.Create("Speakers setup"));
            AddAssert("no reminder: nothing measured on it yet", () => !screen.Reminder.IsShown);

            AddStep("scroll to the button", () => screen.Scroll.ScrollIntoView(find("Test again"), animated: false));
            AddStep("back to setup", () => clickChoice("Test again"));
            AddUntilStep("setup shown", () => text().Contains("| Start |"));
            AddStep("back to the first profile", () => clickChoice(ProfileStore.DEFAULT_PROFILE_NAME));
            AddAssert("reminder again", () => screen.Reminder.IsShown);

            AddStep("back on headphones", () => monitor.Current.Value = headphones);
            AddAssert("reminder gone", () => !screen.Reminder.IsShown);
        }

        [Test]
        public void TestRetestingClearsTheReminder()
        {
            AddStep("finish a test on headphones", () => screen.FinishForTest(TempDatabase.Finished(OffsetTestMode.Audio, 20)));
            AddStep("output becomes the speakers", () => monitor.Current.Value = speakers);
            AddAssert("reminder", () => screen.Reminder.IsShown);
            AddStep("test again on the speakers", () => screen.FinishForTest(TempDatabase.Finished(OffsetTestMode.Audio, 10)));
            AddAssert("reminder gone", () => !screen.Reminder.IsShown);
        }

        [Test]
        public void TestWorksWithoutStorage()
        {
            AddStep("show with an old database", () =>
            {
                temp?.Dispose();
                temp = new TempDatabase(path => LocalDatabase.Open(path, Migrations.ALL[..1]));
                Child = new TestDependencies(
                    (typeof(TimedInputPump), new TimedInputPump(NullTimedInputSource.INSTANCE)),
                    (typeof(MetronomeHost), new MetronomeHost()),
                    (typeof(ProfileStore), new ProfileStore(temp.Database)))
                {
                    RelativeSizeAxes = Axes.Both,
                    Child = new ScreenStack(screen = new OffsetScreen()) { RelativeSizeAxes = Axes.Both },
                };
            });
            AddUntilStep("loaded", () => screen.IsLoaded);
            AddAssert("explains", () => text().Contains("Profiles aren't available"));
            AddAssert("no new-profile button", () => !text().Contains("New profile"));
            AddStep("finish a test", () => screen.FinishForTest(TempDatabase.Finished(OffsetTestMode.Audio, 20)));
            AddAssert("results still shown", () => screen.Results != null && text().Contains("Not saved"));
        }

        [Test]
        public void TestTemporaryStorageSaysSo()
        {
            AddStep("show with a stand-in database", () =>
            {
                temp?.Dispose();
                temp = new TempDatabase(path => LocalDatabase.Open(path, Migrations.ALL, isTemporary: true));
                Child = new TestDependencies(
                    (typeof(TimedInputPump), new TimedInputPump(NullTimedInputSource.INSTANCE)),
                    (typeof(MetronomeHost), new MetronomeHost()),
                    (typeof(ProfileStore), new ProfileStore(temp.Database)))
                {
                    RelativeSizeAxes = Axes.Both,
                    Child = new ScreenStack(screen = new OffsetScreen()) { RelativeSizeAxes = Axes.Both },
                };
            });
            AddUntilStep("loaded", () => screen.IsLoaded);
            AddAssert("picker says so", () => text().Contains("kept for this session only"));
            AddStep("finish a test", () => screen.FinishForTest(TempDatabase.Finished(OffsetTestMode.Audio, 20)));
            AddAssert("result says so", () => text().Contains("Kept for this session only, in My setup."));
        }

        [Test]
        public void TestLeftScreenStopsListening()
        {
            Offset.RetestReminder old = null!;

            AddStep("finish a test on headphones", () => screen.FinishForTest(TempDatabase.Finished(OffsetTestMode.Audio, 20)));
            AddStep("leave the screen", () =>
            {
                old = screen.Reminder;
                var holder = (TestDependencies)Child;
                holder.Remove(holder.Children[1], true);
            });
            AddStep("output becomes the speakers", () => monitor.Current.Value = speakers);
            AddAssert("the old reminder didn't react", () => !old.IsShown);
        }

        protected override void Dispose(bool isDisposing)
        {
            base.Dispose(isDisposing);
            temp?.Dispose();
        }

        private SpriteText find(string label) => screen.ChildrenOfType<SpriteText>().First(t => t.Text.ToString() == label);

        private void clickChoice(string label)
        {
            var target = find(label);
            InputManager.MoveMouseTo(target);
            InputManager.Click(osuTK.Input.MouseButton.Left);
        }

        private string text() => "| " + string.Join(" | ", screen.ChildrenOfType<SpriteText>().Where(visible).Select(t => t.Text.ToString())) + " |";

        private bool visible(Drawable d)
        {
            for (Drawable? p = d; p != null && p != screen; p = p.Parent)
            {
                if (p.Alpha <= 0 || !p.IsPresent)
                    return false;
            }

            return true;
        }
    }
}
