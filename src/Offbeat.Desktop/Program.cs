using Offbeat.Game;
using osu.Framework;
using osu.Framework.Platform;

namespace Offbeat.Desktop
{
    public static class Program
    {
        public static void Main()
        {
            using GameHost host = Host.GetSuitableDesktopHost(@"Offbeat");
            using OffbeatGame game = new OffbeatGame();
            host.Run(game);
        }
    }
}
