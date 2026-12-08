using System;
using Offbeat.Game.Shell;
using Offbeat.Game.Store;
using osu.Framework.Allocation;
using osu.Framework.Graphics;

namespace Offbeat.Game.Presence
{
    /// <summary>What the player is doing, as shown on their Discord profile.</summary>
    /// <param name="Details">The first line: "Training: Stream · 200 BPM".</param>
    /// <param name="State">The second line, if any.</param>
    /// <param name="Since">When it started (Discord shows the time elapsed).</param>
    public sealed record PresenceActivity(string Details, string? State, DateTimeOffset? Since);

    /// <summary>Somewhere to show presence: Discord, from the desktop host.</summary>
    public interface IPresenceSink
    {
        /// <summary>Shows <paramref name="activity"/>, or clears it if null. Any thread; may be called often (the sink limits its own rate).</summary>
        void Show(PresenceActivity? activity);
    }

    /// <summary>
    /// Keeps the player's Discord status up to date: what they're training while a drill or session runs, otherwise which
    /// part of Offbeat they're in. Off unless the player turns it on.
    /// </summary>
    public partial class RichPresence : Component
    {
        public const string SETTING = "discord.presence";

        [Resolved(CanBeNull = true)]
        private LocalDatabase? database { get; set; }


        private PresenceActivity? activity;
        private PresenceActivity? sent;

        private string? lastScreen;
        private bool wasBusy;
        private DateTimeOffset screenSince = DateTimeOffset.UtcNow;

        public RichPresence(IPresenceSink? sink)
        {
            Sink = sink;
        }

        /// <summary>The shell, for which screen the player's on (set by the game: the shell caches itself only for its own children).</summary>
        public OffbeatShell? Shell { get; set; }

        /// <summary>Where it goes; null where there's no Discord to talk to (then nothing's offered).</summary>
        public IPresenceSink? Sink { get; }

        /// <summary>Whether the player wants it shown.</summary>
        public bool Enabled
        {
            get => Sink != null && (enabled ??= database?.GetSetting(SETTING) == "1");
            set
            {
                enabled = value;
                database?.SetSetting(SETTING, value ? "1" : string.Empty);
            }
        }

        // Read once, then kept: Update asks every frame.
        private bool? enabled;

        /// <summary>What's shown now (for tests).</summary>
        public PresenceActivity? Current => sent;

        /// <summary>Shows a drill or session in progress, until <see cref="Stopped"/>.</summary>
        public void Training(string what, string? detail = null) => activity = new PresenceActivity(clip($"Training: {what}"), detail == null ? null : clip(detail), DateTimeOffset.UtcNow);

        /// <summary>The drill or session is over: back to showing where the player is.</summary>
        public void Stopped() => activity = null;

        protected override void Update()
        {
            base.Update();

            if (Sink == null)
                return;

            string? screen = Shell?.CurrentScreen?.Title;
            bool busy = Shell?.InputLocked == true;
            if (screen != lastScreen || busy != wasBusy)
            {
                // A new screen ends whatever the last one was showing.
                if (screen != lastScreen)
                    activity = null;
                lastScreen = screen;
                wasBusy = busy;
                screenSince = DateTimeOffset.UtcNow;
            }

            PresenceActivity? wanted = !Enabled ? null : activity ?? fallback(screen, busy);

            // Nothing goes to Discord until there's something to show: off means not talking to it at all.
            if (wanted == sent)
                return;

            sent = wanted;
            Sink.Show(wanted);
        }

        /// <summary>Where the player is, when no screen has said more: tests (input locked) by screen, otherwise browsing.</summary>
        private PresenceActivity? fallback(string? screen, bool busy) => screen switch
        {
            null => null,
            "Offset" when busy => new PresenceActivity("Measuring their offset", null, screenSince),
            "Hardware" when busy => new PresenceActivity("Testing their hardware", null, screenSince),
            _ when busy => new PresenceActivity("Training", null, screenSince),
            "Home" => new PresenceActivity("In the menus", null, screenSince),
            _ => new PresenceActivity($"Looking at {screen}", null, screenSince),
        };

        /// <summary>Discord takes at most 128 characters a line.</summary>
        private static string clip(string text) => text.Length <= 128 ? text : text[..127] + "…";
    }
}
