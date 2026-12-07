using System;
using Offbeat.Core.Input;
using Offbeat.Desktop.Input;
using Offbeat.Game;
using osu.Framework;
using osu.Framework.Logging;
using osu.Framework.Platform;

namespace Offbeat.Desktop
{
    public static class Program
    {
        public static void Main()
        {
            // osu-framework turns on SDL's Raw Input keyboard, which would compete with our own listener
            // for the process's single keyboard registration. Environment variables override SDL hints
            // set at normal priority, so this keeps SDL on ordinary key messages. Must run before SDL loads.
            Environment.SetEnvironmentVariable("SDL_WINDOWS_RAW_KEYBOARD", "0");

            // FriendlyGameName is the window title and SDL's app name (shown by Windows in places such as
            // the volume mixer). Without it the framework uses its own name.
            using GameHost host = Host.GetSuitableDesktopHost(@"Offbeat", new HostOptions { FriendlyGameName = "Offbeat" });

            using RawInputListener? listener = startInput();
            using OffbeatGame game = new OffbeatGame(listener ?? (ITimedInputSource)NullTimedInputSource.INSTANCE);
            host.Run(game);

            if (listener != null && OperatingSystem.IsWindows())
                Logger.Log($"Precise input on exit: {listener.Stats}");
        }

        private static RawInputListener? startInput()
        {
            if (!OperatingSystem.IsWindows())
                return null;

            try
            {
                return RawInputListener.Start(new RawInputOptions { Log = message => Logger.Log(message, level: LogLevel.Important) });
            }
            catch (InvalidOperationException e)
            {
                // The app still works on framework input; timing-critical features will report it.
                Logger.Error(e, "Precise input is unavailable.");
                return null;
            }
        }
    }
}
