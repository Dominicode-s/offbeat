using System;
using osu.Framework.Graphics;
using osu.Framework.Logging;

namespace Offbeat.Game.Audio
{
    /// <summary>
    /// Owns the game's <see cref="Audio.Metronome"/>. Creates it once osu-framework has initialised audio, and
    /// recreates it if its stream is lost (e.g. the audio device changed and BASS was reinitialised).
    /// </summary>
    public partial class MetronomeHost : Component
    {
        private const double retry_interval_ms = 1000;

        private double lastAttempt = double.NegativeInfinity;
        private bool loggedFailure;

        /// <summary>The metronome, or null while audio is unavailable.</summary>
        public Metronome? Metronome { get; private set; }

        /// <summary>Raised on the update thread when <see cref="Metronome"/> is replaced (callers must restart it).</summary>
        public event Action<Metronome?>? MetronomeChanged;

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
                replace(Metronome.Create());
            }
            catch (InvalidOperationException e)
            {
                // Typically: audio not initialised yet, or no output device. Retried every second.
                if (!loggedFailure)
                {
                    loggedFailure = true;
                    Logger.Error(e, "Metronome unavailable (will keep retrying).");
                }
            }
        }

        private void replace(Metronome? metronome)
        {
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
