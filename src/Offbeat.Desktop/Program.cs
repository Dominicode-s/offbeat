using System;
using System.Runtime;
using System.Threading;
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
        /// <summary>
        /// The Discord application Rich Presence shows as ("Playing Offbeat"). Public, not a secret: set it to the id of the
        /// application made at discord.com/developers. Until it's set (here or in OFFBEAT_DISCORD_APPLICATION_ID) Discord
        /// isn't offered.
        /// </summary>
        public const string? DISCORD_APPLICATION_ID = null;

        /// <param name="args">
        /// For testing: <c>--screen=NAME</c> opens that rail destination first (e.g. <c>--screen=timing</c>); <c>--portable</c> keeps
        /// all data (the database, logs) next to the executable instead of in the user's app data.
        /// </param>
        public static void Main(string[] args)
        {
            // osu-framework turns on SDL's Raw Input keyboard, which would compete with our own listener
            // for the process's single keyboard registration. Environment variables override SDL hints
            // set at normal priority, so this keeps SDL on ordinary key messages. Must run before SDL loads.
            Environment.SetEnvironmentVariable("SDL_WINDOWS_RAW_KEYBOARD", "0");

            // One Offbeat at a time (two would share the database and fight over raw input). Starting it again while
            // it runs, perhaps hidden in the tray, brings that one back instead.
            // (Named events are Windows-only in .NET, so elsewhere there's no guard.)
            // Started by an update: the old version is still on its way out, holding the guard below. Wait for it.
            string? afterUpdate = Array.Find(args, a => a.StartsWith(Updates.ZipInstaller.AFTER_UPDATE, StringComparison.Ordinal));
            if (afterUpdate != null && int.TryParse(afterUpdate[Updates.ZipInstaller.AFTER_UPDATE.Length..], out int oldProcess))
                waitForExit(oldProcess);

            bool first = true;
            using var instance = OperatingSystem.IsWindows() ? new Mutex(true, @"Local\Offbeat.Instance", out first) : null;
            using var showSignal = OperatingSystem.IsWindows() ? new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\Offbeat.Show") : null;
            if (showSignal != null && !first)
            {
                if (OperatingSystem.IsWindows())
                    Tray.TrayNative.AllowSetForegroundWindow(Tray.TrayNative.ASFW_ANY);
                showSignal.Set();
                return;
            }

            // Input timestamps are taken in managed code, so a blocking garbage collection can delay them.
            // Avoid blocking gen2 collections where possible.
            GCSettings.LatencyMode = GCLatencyMode.SustainedLowLatency;

            // FriendlyGameName is the window title and SDL's app name (shown by Windows in places such as
            // the volume mixer). Without it the framework uses its own name.
            using GameHost host = Host.GetSuitableDesktopHost(@"Offbeat", new HostOptions
            {
                FriendlyGameName = "Offbeat",
                PortableInstallation = Array.Exists(args, a => a.Equals("--portable", StringComparison.OrdinalIgnoreCase)),
            });

            var installer = Environment.ProcessPath is string exe ? new Updates.ZipInstaller(exe, args) : null;

            // The files the last update moved aside (and only those), now the old version's gone. Every start, so a restart
            // by hand after an update still tidies up.
            installer?.CleanUp();

            using RawInputListener? listener = startInput();
            using Tray.TrayIcon? tray = startTray();
            string? discordId = Environment.GetEnvironmentVariable("OFFBEAT_DISCORD_APPLICATION_ID") ?? DISCORD_APPLICATION_ID;
            using var discord = OperatingSystem.IsWindows() && discordId is { Length: > 0 } ? new Presence.DiscordPresence(discordId) : null;
            using OffbeatGame game = new OffbeatGame(listener ?? (ITimedInputSource)NullTimedInputSource.INSTANCE)
            {
                Credentials = OperatingSystem.IsWindows() ? new Online.WindowsCredentialStore() : new Offbeat.Game.Online.MemoryCredentialStore(),
                Tray = tray,
                PresenceSink = discord,
                UpdateInstaller = installer,
                InitialScreen = Array.Find(args, a => a.StartsWith("--screen=", StringComparison.OrdinalIgnoreCase))?["--screen=".Length..],
            };
            var showWait = showSignal == null ? null : ThreadPool.RegisterWaitForSingleObject(showSignal, (_, _) => game.ShowWindow(), null, Timeout.Infinite, executeOnlyOnce: false);
            host.Run(game);
            showWait?.Unregister(null);

            if (listener != null && OperatingSystem.IsWindows())
                Logger.Log($"Precise input on exit: {listener.Stats}; GC latency mode {GCSettings.LatencyMode}");
        }

        private static void waitForExit(int processId)
        {
            try
            {
                using var old = System.Diagnostics.Process.GetProcessById(processId);
                old.WaitForExit(TimeSpan.FromSeconds(60));
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                // Already gone.
            }
        }

        private static Tray.TrayIcon? startTray()
        {
            if (!OperatingSystem.IsWindows())
                return null;

            try
            {
                return Tray.TrayIcon.Start();
            }
            catch (InvalidOperationException e)
            {
                // No reminders or closing to the tray; everything else works.
                Logger.Error(e, "The tray icon is unavailable.");
                return null;
            }
        }

        private static RawInputListener? startInput()
        {
            if (!OperatingSystem.IsWindows())
                return null;

            try
            {
                return RawInputListener.Start(new RawInputOptions { Log = message => Logger.Log(message, level: LogLevel.Important) });
            }
            catch (Exception e) when (e is InvalidOperationException or PlatformNotSupportedException)
            {
                // The app still works on framework input; timing-critical features will report it.
                Logger.Error(e, "Precise input is unavailable.");
                return null;
            }
        }
    }
}
