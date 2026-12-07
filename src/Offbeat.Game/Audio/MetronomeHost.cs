using System;
using osu.Framework.Allocation;
using osu.Framework.Audio;
using osu.Framework.Bindables;
using osu.Framework.Graphics;
using osu.Framework.Logging;

namespace Offbeat.Game.Audio
{
    /// <summary>
    /// Owns the game's <see cref="Audio.Metronome"/>. Creates it on the output device osu-framework is using once
    /// that device is initialised, and recreates it when the device changes or its stream is lost.
    /// </summary>
    public partial class MetronomeHost : Component
    {
        private const double retry_interval_ms = 1000;

        private readonly Bindable<string> audioDevice = new Bindable<string>(string.Empty);
        private double lastAttempt = double.NegativeInfinity;
        private bool loggedFailure;

        /// <summary>The metronome, or null while audio is unavailable.</summary>
        public Metronome? Metronome { get; private set; }

        /// <summary>Raised on the update thread when <see cref="Metronome"/> is replaced (users must restart it).</summary>
        public event Action<Metronome?>? MetronomeChanged;

        [BackgroundDependencyLoader(true)]
        private void load(AudioManager? audio)
        {
            if (audio == null)
                return;

            // Experimental WASAPI routes the framework's audio through a separate output path with different latency
            // from the metronome's stream, so offsets measured against the metronome wouldn't transfer. Keep it off.
            audio.UseExperimentalWasapi.Value = false;

            audioDevice.BindTo(audio.AudioDevice);
            audioDevice.BindValueChanged(_ => Schedule(() =>
            {
                replace(null);
                lastAttempt = double.NegativeInfinity;
            }));
        }

        protected override void Update()
        {
            base.Update();

            if (Metronome?.Stats.Lost == true)
            {
                Logger.Log("Metronome stream was lost; recreating it.", level: LogLevel.Important);
                replace(null);
            }

            if (Metronome != null || Time.Current - lastAttempt < retry_interval_ms)
                return;

            lastAttempt = Time.Current;

            try
            {
                replace(Metronome.Create(audioDevice.Value));
                loggedFailure = false;
            }
            catch (Exception e)
            {
                // Typically: the device isn't initialised yet (startup, or just switched), or there's no output device.
                // Retried every second; anything else is logged once rather than taking the game down.
                if (!loggedFailure)
                {
                    loggedFailure = true;
                    Logger.Error(e, "Metronome unavailable (will keep retrying).");
                }
            }
        }

        private void replace(Metronome? metronome)
        {
            if (Metronome == null && metronome == null)
                return;

            Metronome?.Dispose();
            Metronome = metronome;
            MetronomeChanged?.Invoke(metronome);
        }

        protected override void Dispose(bool isDisposing)
        {
            Metronome?.Dispose();
            Metronome = null;
            base.Dispose(isDisposing);
        }
    }
}
