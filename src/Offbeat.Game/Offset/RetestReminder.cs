using Offbeat.Game.Audio;
using Offbeat.Game.Graphics;
using Offbeat.Game.Store;
using osu.Framework.Allocation;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;

namespace Offbeat.Game.Offset
{
    /// <summary>
    /// Says when the audio output has changed since the current profile's offset was measured: a different output usually
    /// means a different offset. Hidden otherwise.
    /// </summary>
    public partial class RetestReminder : CompositeDrawable
    {
        [Resolved(CanBeNull = true)]
        private ProfileStore? store { get; set; }

        [Resolved(CanBeNull = true)]
        private AudioOutputMonitor? monitor { get; set; }

        private TextFlowContainer text = null!;

        /// <summary>Whether the reminder is showing.</summary>
        public bool IsShown => Message != null;

        /// <summary>What it says, while shown.</summary>
        public string? Message { get; private set; }

        [BackgroundDependencyLoader]
        private void load()
        {
            Width = 640;
            AutoSizeAxes = Axes.Y;
            Alpha = 0;

            InternalChild = text = new TextFlowContainer(t =>
            {
                t.Font = OffbeatFont.Sans(OffbeatFont.BODY);
                t.Colour = OffbeatColours.SIGNAL;
            })
            {
                RelativeSizeAxes = Axes.X,
                AutoSizeAxes = Axes.Y,
            };
        }

        protected override void LoadComplete()
        {
            base.LoadComplete();
            monitor?.Current.BindValueChanged(_ => Refresh(), true);
        }

        /// <summary>Checks again: call after the profile changes or a result is saved.</summary>
        public void Refresh()
        {
            if (store?.IsAvailable != true || monitor == null)
            {
                show(null);
                return;
            }

            var current = monitor.Current.Value;
            var latest = store.LatestAudioResult(store.Current());

            show(ProfileStore.NeedsRetest(latest, current)
                ? $"Your audio output has changed since this profile's offset was measured (on {latest!.Device!.Name}, now {current!.Name}). "
                  + "Test again, or switch to the profile for this output."
                : null);
        }

        private void show(string? message)
        {
            Message = message;
            text.Text = message ?? string.Empty;
            this.FadeTo(IsShown ? 1 : 0, 100);
        }
    }
}
