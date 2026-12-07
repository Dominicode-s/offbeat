using Offbeat.Game;
using osu.Framework;
using osu.Framework.Platform;

namespace Offbeat.Desktop
{
    public static class Program
    {
        public static void Main()
        {
            // FriendlyGameName is the window title and SDL's app name (shown by Windows in places such as
            // the volume mixer). Without it the framework uses its own name.
            using GameHost host = Host.GetSuitableDesktopHost(@"Offbeat", new HostOptions { FriendlyGameName = "Offbeat" });
            using OffbeatGame game = new OffbeatGame();
            host.Run(game);
        }
    }
}
