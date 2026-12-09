using System;
using System.Linq;
using Offbeat.Core.Input;
using Offbeat.Game.Audio;
using Offbeat.Game.Input;
using Offbeat.Game.Screens;
using Offbeat.Game.Shell;
using Offbeat.Game.Store;
using osu.Framework.Allocation;
using osu.Framework.Graphics;
using osu.Framework.Input.Handlers.Mouse;
using osu.Framework.Logging;
using osu.Framework.Platform;


namespace Offbeat.Game
{
    public partial class OffbeatGame : OffbeatGameBase
    {
        private readonly TimedInputPump timedInput;
        private readonly MetronomeHost metronome = new MetronomeHost();
        private readonly AudioOutputMonitor outputMonitor = new AudioOutputMonitor();
        private OffbeatShell shell = null!;
        private LocalDatabase? database;
        private DependencyContainer dependencies = null!;

        /// <summary>The rail destination to open first, by title (case-insensitive); Home if null or unknown.</summary>
        public string? InitialScreen { get; init; }

        /// <summary>Where the session token is kept: Windows Credential Manager from the desktop host, memory otherwise.</summary>
        public Online.ICredentialStore Credentials { get; init; } = new Online.MemoryCredentialStore();

        /// <summary>The notification-area icon, from the desktop host on Windows.</summary>
        public Reminders.ITray? Tray { get; init; }

        private Reminders.ReminderService reminders = null!;

        /// <summary>Discord, from the desktop host when it's set up with an application id.</summary>
        public Presence.IPresenceSink? PresenceSink { get; init; }

        private Presence.RichPresence presence = null!;

        /// <summary>Installs updates: from the desktop host.</summary>
        public Updates.IUpdateInstaller? UpdateInstaller { get; init; }

        private Updates.UpdateChecker updates = null!;
        private bool quitting;

        private Online.Account account = null!;
        private readonly Online.Submissions submissions = new Online.Submissions();
        private readonly Maps.MapImports mapImports = new Maps.MapImports();

        public OffbeatGame()
            : this(NullTimedInputSource.INSTANCE)
        {
        }

        public OffbeatGame(ITimedInputSource timedInput)
        {
            this.timedInput = new TimedInputPump(timedInput);
        }

        protected override IReadOnlyDependencyContainer CreateChildDependencies(IReadOnlyDependencyContainer parent)
        {
            dependencies = new DependencyContainer(base.CreateChildDependencies(parent));
            dependencies.Cache(timedInput);
            dependencies.Cache(metronome);
            dependencies.Cache(outputMonitor);
            dependencies.Cache(account = new Online.Account(Credentials) { DefaultServer = Online.Account.OFFICIAL_SERVER });
            dependencies.Cache(submissions);
            dependencies.Cache(mapImports);
            dependencies.Cache(reminders = new Reminders.ReminderService(Tray));
            dependencies.Cache(presence = new Presence.RichPresence(PresenceSink));
            dependencies.Cache(updates = new Updates.UpdateChecker(UpdateInstaller)
            {
                Exit = () =>
                {
                    quitting = true;
                    Exit();
                },
            });
            return dependencies;
        }

        [BackgroundDependencyLoader]
        private void load(GameHost host)
        {
            // In the same folder as the framework's own files (%APPDATA%\Offbeat on Windows).
            // Never fails: a damaged or unreadable database is replaced or stood in for, and the Home screen says so.
            database = LocalDatabase.OpenForApp(host.Storage.GetFullPath(LocalDatabase.FILE_NAME));
            if (database.Problem != null)
                Logger.Log(database.Problem, level: LogLevel.Important);
            dependencies.Cache(database);
            dependencies.Cache(new ProfileStore(database));
            dependencies.Cache(new RunStore(database));
            dependencies.Cache(new PresetStore(database));
            dependencies.Cache(new PlanStore(database));

            // SDL's relative mouse mode registers its own Raw Input mouse handler, which would take the
            // process's mouse registration away from the precise input listener. Offbeat never needs
            // relative mouse movement, so keep it off.
            foreach (var mouse in host.AvailableInputHandlers.OfType<MouseHandler>())
                mouse.UseRelativeMode.Value = false;

            // The input pump and metronome host first: children update in order, so this frame's input events are
            // delivered before any screen's Update runs.
            reminders.InUse = () => host.IsActive.Value || shell.InputLocked;
            Children = new Drawable[] { timedInput, metronome, outputMonitor, account, submissions, mapImports, reminders, presence, updates, shell = new OffbeatShell() };
            presence.Shell = shell;
            shell.AddDestination("Home", () => new HomeScreen());
            shell.AddDestination("Offset", () => new OffsetScreen());
            shell.AddDestination("Drills", () => new DrillsScreen());
            shell.AddDestination("Training", () => new TrainingScreen());
            shell.AddDestination("Progress", () => new ProgressScreen());
            shell.AddDestination("Leaderboards", () => new LeaderboardsScreen(), startsGroup: true);
            shell.AddDestination("Account", () => new AccountScreen());
            shell.AddDestination("Hardware", () => new HardwareScreen(), startsGroup: true);
            shell.AddDestination("Timing", () => new TimingScreen());
        }

        protected override void LoadComplete()
        {
            base.LoadComplete();

            // A beatmap dropped on the window opens on the Drills screen, ready to pick a stream from.
            Host.Window?.DragDrop += onDragDrop;

            // The window and taskbar icon (the exe carries the same picture as its own icon).
            using (var icon = Resources.GetStream("Icons/offbeat.png"))
            {
                if (icon != null)
                    Host.Window?.SetIconFromStream(icon);
            }

            shell.Navigate(Math.Max(0, shell.Rail.Items.ToList().FindIndex(i => string.Equals(i.Title, InitialScreen, StringComparison.OrdinalIgnoreCase))));
        }

        /// <summary>A file dropped on the window (from the window's thread: handled on the update thread).</summary>
        private void onDragDrop(string path) => Schedule(() =>
        {
            if (!Maps.MapImports.IsBeatmap(path) || shell.InputLocked)
                return;

            // Mid-way through a plan, the map is for that plan: going to Drills would throw the edits away.
            if (shell.CurrentScreen is TrainingScreen { Editor: Training.PlanEditor editor })
            {
                editor.OpenMap(path);
                return;
            }

            mapImports.Request(path);
            shell.NavigateTo("Drills");
        });

        protected override void LoadAsyncComplete()
        {
            base.LoadAsyncComplete();

            if (Tray != null)
            {
                Tray.OpenRequested += () => Schedule(showWindow);
                Tray.QuitRequested += () => Schedule(() =>
                {
                    quitting = true;
                    Exit();
                });
            }
        }

        /// <summary>Closing the window hides it to the tray instead, if the player chose that.</summary>
        protected override bool OnExiting()
        {
            if (!quitting && reminders.KeepInTray && Host.Window != null)
            {
                Logger.Log("Closed to the tray.");

                // Not mid-drill with no window: leaving the screen stops the drill (and its metronome).
                if (shell.InputLocked)
                    shell.Navigate(0);

                Host.Window.Hide();
                return true;
            }

            return base.OnExiting();
        }

        /// <summary>Brings the window back (from the tray, or when Offbeat's started again while running). Any thread.</summary>
        public void ShowWindow() => Schedule(showWindow);

        private void showWindow()
        {
            if (Host.Window == null)
                return;

            Host.Window.Show();
            if (Host.Window.WindowState == osu.Framework.Platform.WindowState.Minimised)
                Host.Window.WindowState = osu.Framework.Platform.WindowState.Normal;
            Host.Window.Raise();
        }

        protected override void Dispose(bool isDisposing)
        {
            Host?.Window?.DragDrop -= onDragDrop;
            base.Dispose(isDisposing);
            database?.Dispose();
        }
    }
}
