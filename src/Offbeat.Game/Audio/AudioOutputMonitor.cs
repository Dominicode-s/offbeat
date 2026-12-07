using Offbeat.Game.Store;
using osu.Framework.Allocation;
using osu.Framework.Audio;
using osu.Framework.Bindables;
using osu.Framework.Graphics;

namespace Offbeat.Game.Audio
{
    /// <summary>
    /// Watches which physical output audio is playing through, including the Windows default device changing underneath
    /// a "Default" selection, so screens can remind the player that their offset needs re-testing.
    /// </summary>
    public partial class AudioOutputMonitor : Component
    {
        /// <summary>How often to look. Device enumeration is cheap, and a couple of seconds' lag is fine for a reminder.</summary>
        public const double POLL_INTERVAL_MS = 2000;

        private readonly bool poll;

        [Resolved(CanBeNull = true)]
        private AudioManager? audio { get; set; }

        /// <summary>The output in use, or null if it can't be determined. Only changes when the output does.</summary>
        public Bindable<AudioDeviceIdentity?> Current { get; } = new Bindable<AudioDeviceIdentity?>();

        /// <param name="poll">False for tests: <see cref="Current"/> is then only what's set on it.</param>
        public AudioOutputMonitor(bool poll = true)
        {
            this.poll = poll;
        }

        protected override void LoadComplete()
        {
            base.LoadComplete();

            if (!poll)
                return;

            Refresh();
            Scheduler.AddDelayed(() => Refresh(), POLL_INTERVAL_MS, repeat: true);
            audio?.AudioDevice.BindValueChanged(_ => Refresh());
        }

        /// <summary>Looks now (e.g. just before saving a result), updating and returning <see cref="Current"/>.</summary>
        public AudioDeviceIdentity? Refresh()
        {
            if (poll && audio != null)
                Current.Value = AudioOutputIdentity.Current(audio.AudioDevice.Value);

            return Current.Value;
        }
    }
}
