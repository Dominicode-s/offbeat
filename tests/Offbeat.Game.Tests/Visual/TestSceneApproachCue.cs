using System.Linq;
using NUnit.Framework;
using Offbeat.Game.Graphics;
using Offbeat.Game.Offset;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Graphics.Shapes;
using osu.Framework.Testing;

namespace Offbeat.Game.Tests.Visual
{
    /// <summary>The offset test's visual cue on a 120 BPM loop, for checking it by eye in the test browser.</summary>
    [TestFixture]
    public partial class TestSceneApproachCue : OffbeatTestScene
    {
        private ApproachCue cue = null!;
        private bool looping;

        [SetUpSteps]
        public void SetUpSteps()
        {
            AddStep("stop looping", () => looping = false);
            AddStep("show cue", () => Children = new Drawable[]
            {
                new Box { RelativeSizeAxes = Axes.Both, Colour = OffbeatColours.INK },
                cue = new ApproachCue(),
            });
        }

        [Test]
        public void TestLoop()
        {
            AddStep("loop at 120 BPM", () => looping = true);
            AddWaitStep("watch a few beats", 20);
        }

        [Test]
        public void TestHiddenOutsideItsWindow()
        {
            AddStep("long before", () => cue.Show(ApproachCue.PREEMPT_MS + 1));
            AddAssert("ring hidden", () => cue.ChildrenOfType<CircularContainer>().Last().Alpha == 0);
            AddStep("at the beat", () => cue.Show(0));
            AddAssert("ring on the target", () => cue.ChildrenOfType<CircularContainer>().Last().Scale.X == 1);
        }

        protected override void Update()
        {
            base.Update();

            // Beats every 500 ms.
            if (looping && cue?.IsLoaded == true)
                cue.Show(500 - Time.Current % 500);
        }
    }
}
