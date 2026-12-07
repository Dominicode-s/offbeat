using osu.Framework.Testing;

namespace Offbeat.Game.Tests.Visual
{
    /// <summary>Runs tests inside an <see cref="OffbeatGameBase"/> (resources, fonts), with a manual input manager for simulating clicks.</summary>
    public abstract partial class OffbeatTestScene : ManualInputManagerTestScene
    {
        protected override ITestSceneTestRunner CreateRunner() => new OffbeatTestSceneTestRunner();

        private sealed partial class OffbeatTestSceneTestRunner : OffbeatGameBase, ITestSceneTestRunner
        {
            private TestSceneTestRunner.TestRunner runner = null!;

            protected override void LoadAsyncComplete()
            {
                base.LoadAsyncComplete();
                Add(runner = new TestSceneTestRunner.TestRunner());
            }

            public void RunTestBlocking(TestScene test) => runner.RunTestBlocking(test);
        }
    }
}
