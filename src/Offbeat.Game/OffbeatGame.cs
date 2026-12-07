using osu.Framework.Allocation;
using osu.Framework.Graphics;
using osu.Framework.Platform;
using osu.Framework.Screens;

namespace Offbeat.Game
{
    public partial class OffbeatGame : OffbeatGameBase
    {
        private ScreenStack screenStack = null!;

        public override void SetHost(GameHost host)
        {
            base.SetHost(host);

            // The framework's default title names itself; Offbeat must present as its own app.
            host.Window?.Title = "Offbeat";
        }

        [BackgroundDependencyLoader]
        private void load()
        {
            Child = screenStack = new ScreenStack { RelativeSizeAxes = Axes.Both };
        }

        protected override void LoadComplete()
        {
            base.LoadComplete();

            screenStack.Push(new MainScreen());
        }
    }
}
