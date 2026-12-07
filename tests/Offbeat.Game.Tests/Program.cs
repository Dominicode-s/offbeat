using osu.Framework;
using osu.Framework.Platform;

namespace Offbeat.Game.Tests
{
    public static class Program
    {
        public static void Main()
        {
            using GameHost host = Host.GetSuitableDesktopHost("offbeat-visual-tests", new HostOptions { FriendlyGameName = "Offbeat visual tests" });
            using var game = new OffbeatTestBrowser();
            host.Run(game);
        }
    }
}
