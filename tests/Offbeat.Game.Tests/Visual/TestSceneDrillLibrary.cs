using System.Linq;
using NUnit.Framework;
using Offbeat.Core.Drills;
using Offbeat.Game.Drills;
using Offbeat.Game.Graphics;
using Offbeat.Game.Store;
using Offbeat.Game.Tests.Store;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Graphics.Sprites;
using osu.Framework.Testing;

namespace Offbeat.Game.Tests.Visual
{
    [TestFixture]
    public partial class TestSceneDrillLibrary : OffbeatTestScene
    {
        private TempDatabase? temp;
        private PresetStore presets = null!;
        private DrillEditor editor = null!;

        [SetUpSteps]
        public void SetUpSteps()
        {
            AddStep("show library", () =>
            {
                temp?.Dispose();
                temp = new TempDatabase();
                presets = new PresetStore(temp.Database);

                Child = new TestDependencies((typeof(PresetStore), presets))
                {
                    RelativeSizeAxes = Axes.Both,
                    Child = new BasicScrollContainer
                    {
                        RelativeSizeAxes = Axes.Both,
                        Padding = new MarginPadding(48),
                        Child = editor = new DrillEditor(),
                    },
                };
            });
            AddUntilStep("loaded", () => editor.IsLoaded);
        }

        [Test]
        public void TestStartsOnAStream()
        {
            AddAssert("stream", () => editor.Spec is StreamDrill { Bpm: 180, Notes: 128 });
            AddAssert("explained", () => text().Contains("Unbroken 1/4 notes"));
            AddAssert("presets shown", () => text().Contains("200 × 256"));
        }

        [Test]
        public void TestChangingTypeAndSettings()
        {
            AddStep("choose bursts", () => click("Burst"));
            AddAssert("burst default", () => editor.Spec is BurstDrill);
            AddAssert("its settings", () => text().Contains("Rest between"));
            AddStep("faster", () => stepper(0).Current += 5);
            AddAssert("tempo changed", () => editor.Spec is BurstDrill { Bpm: 205 });
            AddAssert("described", () => text().Contains("Burst · 205 BPM"));
            AddStep("a preset", () => click("Triples 200"));
            AddAssert("preset loaded", () => editor.Spec is BurstDrill { BurstSize: 3, GapQuarters: 1 });
        }

        [Test]
        public void TestInvalidSettingsAreExplained()
        {
            AddStep("a deathstream", () => editor.Load(new DeathstreamDrill { StartBpm = 395, EndBpm = 395, Seconds = 600 }));
            AddStep("faster still", () => stepper(0).Current = 400);
            AddAssert("problem", () => editor.Problem?.Contains("4096") == true);
            AddAssert("shown", () => text().Contains("At most 4096 notes"));
            AddStep("shorter", () => stepper(2).Current = 60);
            AddAssert("fine again", () => editor.Problem == null);
        }

        [Test]
        public void TestSpeedTestSwitchesLength()
        {
            AddStep("speed", () => click("Speed"));
            AddStep("by taps", () => click("A number of taps"));
            AddAssert("counted", () => editor.Spec is SpeedTestDrill { Taps: 100, Seconds: null });
            AddUntilStep("one stepper, for taps", () => editor.ChildrenOfType<NumberStepper>().Single().Current == 100);
            AddStep("by time", () => click("A time"));
            AddAssert("timed", () => editor.Spec is SpeedTestDrill { Seconds: 10, Taps: null });
            AddUntilStep("one stepper, for seconds", () => editor.ChildrenOfType<NumberStepper>().Count() == 1 && stepper(0).Current == 10);
        }

        [Test]
        public void TestSteppersFollowEachOther()
        {
            AddStep("bursts of 5 varying by 3", () => editor.Load(new BurstDrill { BurstSize = 5, SizeVariation = 3 }));
            AddStep("smaller bursts", () => stepper(1).Current = 4);
            AddAssert("variation limited", () => editor.Spec is BurstDrill { BurstSize: 4, SizeVariation: 2 });
            AddUntilStep("its stepper shows it", () => stepper(2).Current == 2);
            AddStep("more variation", () => stepper(2).Current += 1);
            AddAssert("explained in the library's words", () => editor.Problem == "“Size varies by” must be between 0 and 2.");
        }

        [Test]
        public void TestDeletingPresets()
        {
            AddAssert("saved", () => editor.SavePreset("Mine") == null);
            AddAssert("can delete it", () => editor.LoadedPreset?.Name == "Mine" && text().Contains("Delete \"Mine\""));
            AddStep("delete", () => editor.DeleteLoadedPreset());
            AddAssert("gone", () => presets.All().Count == 0 && !text().Contains("| Mine |"));
            AddAssert("nothing to delete", () => editor.LoadedPreset == null);
            AddAssert("saved again", () => editor.SavePreset("Mine") == null);
            AddStep("load something else", () => editor.Load(new BurstDrill()));
            AddAssert("no longer deletable", () => editor.LoadedPreset == null);
            AddStep("back to streams", () => editor.Load(new StreamDrill()));
            AddAssert("built-in presets can't be", () =>
            {
                click("200 × 256");
                return editor.LoadedPreset == null;
            });
        }

        [Test]
        public void TestSavingPresets()
        {
            AddStep("set a tempo", () => stepper(0).Current = 222);
            AddAssert("saved", () => editor.SavePreset("Fast one") == null);
            AddAssert("listed", () => text().Contains("Fast one"));
            AddAssert("stored", () => presets.All().Single().Spec is StreamDrill { Bpm: 222 });
            AddAssert("duplicate refused", () => editor.SavePreset("fast ONE")?.Contains("already a preset") == true);
            AddStep("another type", () => click("Rhythm"));
            AddAssert("not listed for rhythm", () => !text().Contains("Fast one"));
            AddStep("back to streams", () => click("Stream"));
            AddStep("load it", () => click("Fast one"));
            AddAssert("loaded", () => editor.Spec is StreamDrill { Bpm: 222 });
        }

        protected override void Dispose(bool isDisposing)
        {
            base.Dispose(isDisposing);
            temp?.Dispose();
        }

        private NumberStepper stepper(int index) => editor.ChildrenOfType<NumberStepper>().ElementAt(index);

        private void click(string label)
        {
            var target = editor.ChildrenOfType<SpriteText>().First(t => t.Text.ToString() == label);
            InputManager.MoveMouseTo(target);
            InputManager.Click(osuTK.Input.MouseButton.Left);
        }

        private string text() => "| " + string.Join(" | ", editor.ChildrenOfType<SpriteText>().Where(t => t.IsPresent).Select(t => t.Text.ToString())) + " |";
    }
}
