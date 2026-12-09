using System.Linq;
using NUnit.Framework;
using Offbeat.Core.Input;
using Offbeat.Core.Scoring;
using Offbeat.Game.Audio;
using Offbeat.Game.Graphics;
using Offbeat.Game.Input;
using Offbeat.Game.Screens;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Sprites;
using osu.Framework.Screens;
using osu.Framework.Testing;

namespace Offbeat.Game.Tests.Visual
{
    [TestFixture]
    public partial class TestSceneOffsetScreen : OffbeatTestScene
    {
        private OffsetScreen screen = null!;

        [SetUpSteps]
        public void SetUpSteps()
        {
            AddStep("show offset screen", () =>
            {
                Child = new TestDependencies(
                    (typeof(TimedInputPump), new TimedInputPump(NullTimedInputSource.INSTANCE)),
                    (typeof(MetronomeHost), new MetronomeHost()))
                {
                    RelativeSizeAxes = Axes.Both,
                    Child = new ScreenStack(screen = new OffsetScreen()) { RelativeSizeAxes = Axes.Both },
                };
            });
            AddUntilStep("loaded", () => screen.IsLoaded);
        }

        [Test]
        public void TestModesDescribeThemselves()
        {
            AddAssert("audio is the default", () => text().Contains("Clicks only"));
            AddStep("choose visual", () => click("Visual"));
            AddAssert("describes visual", () => text().Contains("silent approach circle"));
            AddStep("choose combined", () => click("Combined"));
            AddAssert("describes combined", () => text().Contains("like gameplay"));
        }

        [Test]
        public void TestTempoIsClamped()
        {
            AddRepeatStep("faster", () => click("+"), 12);
            AddAssert("audio: 120 BPM at most", () => text().Contains("| 120 BPM |"));
            AddStep("choose visual", () => click("Visual"));
            AddRepeatStep("faster", () => click("+"), 12);
            AddAssert("visual: 200 BPM at most", () => text().Contains("| 200 BPM |"));
            AddStep("back to audio", () => click("Audio"));
            AddAssert("brought down to 120", () => text().Contains("| 120 BPM |"));
            AddRepeatStep("slower", () => click("−"), 15);
            AddAssert("audio: 60 BPM at least, for wireless headphones", () => text().Contains("| 60 BPM |"));
            AddStep("choose visual", () => click("Visual"));
            AddAssert("visual: brought up to 90", () => text().Contains("| 90 BPM |"));
        }

        [Test]
        public void TestRefusesWithoutPreciseInput()
        {
            // The test pump uses the null source: no taps could ever be measured, so it must not start.
            AddStep("start", () => click("Start"));
            AddAssert("explains", () => text().Contains("Precise input isn't available"));
            AddAssert("no session", () => screen.Session == null);
            AddAssert("running panel hidden", () => !text().Contains("Escape stops"));
        }

        [Test]
        public void TestStartTestRejectsAudioAboveItsTopTempo()
        {
            AddAssert("throws", () =>
            {
                try
                {
                    screen.StartTest(OffsetTestMode.Audio, 180);
                    return false;
                }
                catch (System.ArgumentOutOfRangeException)
                {
                    return true;
                }
            });
        }

        [Test]
        public void TestStartTestRejectsVisualBelowItsSlowestTempo()
        {
            AddAssert("throws", () =>
            {
                try
                {
                    screen.StartTest(OffsetTestMode.Visual, 60);
                    return false;
                }
                catch (System.ArgumentOutOfRangeException)
                {
                    return true;
                }
            });
        }

        [Test]
        public void TestShowResultsHidesSetup()
        {
            AddStep("show a finished test", () =>
            {
                var session = new OffsetTestSession(OffsetTestMode.Audio, 120);
                for (int beat = 0; !session.IsComplete; beat++)
                {
                    long beatTime = 2_000_000_000L + beat * 500_000_000L;
                    session.Add(beatTime + 20_000_000 + (beat % 3 - 1) * 1_000_000, beat, beatTime);
                }

                screen.ShowResults(session);
            });
            AddUntilStep("setup hidden", () => !text().Contains("| Start |"));
            AddAssert("results shown", () => text().Contains("Test again"));
            AddStep("test again", () => click("Test again"));
            AddUntilStep("setup back", () => text().Contains("| Start |") && !text().Contains("Test again"));
        }

        private void click(string label)
        {
            // The stepper's − and + are drawn, not text.
            Drawable target = screen.ChildrenOfType<StepperBox.StepButton>().FirstOrDefault(s => s.Symbol == label)
                              ?? (Drawable)screen.ChildrenOfType<SpriteText>().First(t => t.Text.ToString() == label);
            InputManager.MoveMouseTo(target);
            InputManager.Click(osuTK.Input.MouseButton.Left);
        }

        /// <summary>Text actually visible: the sprite and all its parents up to the screen are shown.</summary>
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
