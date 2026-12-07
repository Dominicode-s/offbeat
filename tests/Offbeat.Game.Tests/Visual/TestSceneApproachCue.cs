using NUnit.Framework;
using Offbeat.Game.Graphics;
using Offbeat.Game.Offset;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Shapes;
using osu.Framework.Testing;

namespace Offbeat.Game.Tests.Visual
{
    /// <summary>The offset test's visual cue, on a loop for checking by eye in the test browser, plus its rules.</summary>
    [TestFixture]
    public partial class TestSceneApproachCue : OffbeatTestScene
    {
        private ApproachCue cue = null!;
        private double loopIntervalMs;

        [SetUpSteps]
        public void SetUpSteps()
        {
            AddStep("stop looping", () => loopIntervalMs = 0);
            AddStep("show cue", () => Children = new Drawable[]
            {
                new Box { RelativeSizeAxes = Axes.Both, Colour = OffbeatColours.INK },
                cue = new ApproachCue(),
            });
        }

        [TestCase(120)]
        [TestCase(200)]
        public void TestLoop(double bpm)
        {
            AddStep($"loop at {bpm} BPM", () =>
            {
                loopIntervalMs = 60_000 / bpm;
                cue.SetBeatInterval(loopIntervalMs);
            });
            AddWaitStep("watch a few beats", 20);
        }

        [TestCase(120)]
        [TestCase(200)]
        public void TestEachRingStartsOpenAndFadesIn(double bpm)
        {
            AddStep("set tempo", () => cue.SetBeatInterval(60_000 / bpm));
            AddAssert("preempt fits in a beat", () => cue.PreemptMs < 60_000 / bpm);
            AddStep("just after the previous beat", () => cue.Show(60_000 / bpm - 1, 1));
            AddAssert("next ring not shown yet", () => cue.ApproachRing.Alpha == 0);
            AddStep("as it starts closing", () => cue.Show(cue.PreemptMs - 1, 60_000 / bpm - cue.PreemptMs + 1));
            AddAssert("fully open and faint", () => cue.ApproachRing.Scale.X > 2.9f && cue.ApproachRing.Alpha < 0.1f);
        }

        [Test]
        public void TestRingLandsOnTheTargetAndRests()
        {
            AddStep("at the beat", () => cue.Show(0, -1));
            AddAssert("approach ring on the target", () => cue.ApproachRing.Scale.X == 1 && cue.ApproachRing.Alpha == 1);
            AddStep("just after", () => cue.Show(400, 10));
            AddAssert("rests on the target, fading", () => cue.LandedRing.Alpha is > 0.8f and < 1);
            AddStep("hold over", () => cue.Show(300, ApproachCue.HOLD_MS + 1));
            AddAssert("gone", () => cue.LandedRing.Alpha == 0);
        }

        [Test]
        public void TestClear()
        {
            AddStep("show then clear", () =>
            {
                cue.Show(0, 10);
                cue.Clear();
            });
            AddAssert("nothing shown", () => cue.ApproachRing.Alpha == 0 && cue.LandedRing.Alpha == 0);
        }

        protected override void Update()
        {
            base.Update();

            if (loopIntervalMs > 0 && cue?.IsLoaded == true)
            {
                double sincePrevious = Time.Current % loopIntervalMs;
                cue.Show(loopIntervalMs - sincePrevious, sincePrevious);
            }
        }
    }
}
