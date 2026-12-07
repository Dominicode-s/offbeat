using System;
using System.Runtime.InteropServices;
using System.Threading;
using ManagedBass;
using Offbeat.Core.Audio;
using Offbeat.Core.Timing;

namespace Offbeat.Game.Audio
{
    /// <summary>Health and accuracy of the audio clock, for the debug screen.</summary>
    /// <param name="SampleRate">The stream's nominal rate.</param>
    /// <param name="MeasuredSampleRate">Its rate measured against <see cref="Clock"/>; the difference is the device's clock drift.</param>
    /// <param name="Observations">Position samples taken.</param>
    /// <param name="Rejected">Samples ignored as outliers.</param>
    /// <param name="Resets">Times the mapping changed (e.g. an audio underrun) and the fit started over.</param>
    /// <param name="WorstErrorNanos">Largest difference between an accepted sample and the fit's prediction for it, since start.</param>
    /// <param name="OutputLatencyEstimateMs">BASS's estimate of output latency. Informational: the offset test measures the real total.</param>
    /// <param name="Lost">The stream stopped unexpectedly (e.g. the audio device changed); restart to recover.</param>
    public readonly record struct AudioClockStats(
        int SampleRate,
        double MeasuredSampleRate,
        long Observations,
        long Rejected,
        long Resets,
        long WorstErrorNanos,
        int OutputLatencyEstimateMs,
        bool Lost);

    /// <summary>
    /// A sample-accurate metronome on its own BASS stream, with a clock mapping between its sample frames and
    /// <see cref="Clock"/> time.
    /// </summary>
    /// <remarks>
    /// Clicks are written into the stream at exact sample frames, and a sampler thread continuously observes which
    /// frame is playing to fit the frame → time mapping (see <see cref="AudioClockFit"/>). A beat's time is therefore
    /// "when its first sample is played" in the same clock domain as input events. The constant output latency on
    /// top of that (driver, DAC, headphones) is what the offset test measures.
    /// </remarks>
    public sealed class Metronome : IDisposable
    {
        private const int channels = 2;
        private const int bytes_per_frame = channels * sizeof(float);

        private readonly int stream;
        private readonly StreamProcedure procedure; // kept alive: BASS holds a native pointer to it
        private readonly ClickTrack track;
        private readonly AudioClockFit fit;
        private readonly object fitLock = new object();
        private readonly Thread sampler;
        private readonly int latencyMs;

        private float[] renderBuffer = new float[4096];
        private long framesRendered;
        private long observations, worstError;
        private volatile bool running = true, lost;

        private Metronome(int stream, int sampleRate, StreamProcedure procedure, ClickTrack track, int latencyMs)
        {
            this.stream = stream;
            this.procedure = procedure;
            this.track = track;
            this.latencyMs = latencyMs;
            SampleRate = sampleRate;
            fit = new AudioClockFit(sampleRate);
            sampler = new Thread(sample) { Name = "Offbeat audio clock", IsBackground = true, Priority = ThreadPriority.AboveNormal };
        }

        public int SampleRate { get; }

        /// <summary>Whether the clock mapping has enough data to be used.</summary>
        public bool IsReady
        {
            get
            {
                lock (fitLock)
                    return fit.IsReady;
            }
        }

        /// <summary>
        /// Creates the metronome on the BASS device osu-framework initialised. Silent until <see cref="Start"/>.
        /// </summary>
        /// <exception cref="InvalidOperationException">No initialised BASS device, or the stream couldn't be created.</exception>
        public static Metronome Create()
        {
            selectInitialisedDevice();

            if (!Bass.GetInfo(out var info))
                throw new InvalidOperationException($"BASS_GetInfo failed: {Bass.LastError}");

            int sampleRate = info.SampleRate > 0 ? info.SampleRate : 48000;
            var track = new ClickTrack(sampleRate, channels);
            Metronome? metronome = null;

            // The callback can't reference the instance before it exists, so route through a local.
            StreamProcedure procedure = (handle, buffer, length, user) => metronome!.render(buffer, length);

            int stream = Bass.CreateStream(sampleRate, channels, BassFlags.Float, procedure);
            if (stream == 0)
                throw new InvalidOperationException($"BASS_StreamCreate failed: {Bass.LastError}");

            // Matching the device rate avoids resampling. No playback buffering: data is requested just in time,
            // which keeps the lead-in for a new tempo short.
            Bass.ChannelSetAttribute(stream, ChannelAttribute.Buffer, 0);

            int latency = info.Latency > 0 ? info.Latency : Bass.DeviceBufferLength + Bass.UpdatePeriod;
            metronome = new Metronome(stream, sampleRate, procedure, track, latency);

            if (!Bass.ChannelPlay(stream))
            {
                Bass.StreamFree(stream);
                throw new InvalidOperationException($"BASS_ChannelPlay failed: {Bass.LastError}");
            }

            metronome.sampler.Start();
            return metronome;
        }

        /// <summary>Playback volume, 0 to 1.</summary>
        public double Volume
        {
            get => Bass.ChannelGetAttribute(stream, ChannelAttribute.Volume);
            set => Bass.ChannelSetAttribute(stream, ChannelAttribute.Volume, Math.Clamp(value, 0, 1));
        }

        /// <summary>
        /// Starts clicking at <paramref name="bpm"/>. Beat 0 sounds after at least <paramref name="leadIn"/>,
        /// so it's never scheduled into audio that has already been rendered.
        /// </summary>
        /// <returns>The frame of beat 0.</returns>
        public long Start(double bpm, TimeSpan leadIn, int accentEvery = 4)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(bpm);

            lock (track)
            {
                track.FramesPerBeat = SampleRate * 60.0 / bpm;
                track.AccentEvery = accentEvery;
                track.FirstBeatFrame = Interlocked.Read(ref framesRendered) + (long)(leadIn.TotalSeconds * SampleRate);
                return track.FirstBeatFrame;
            }
        }

        public void Stop()
        {
            lock (track)
                track.FirstBeatFrame = long.MaxValue;
        }

        /// <summary>The frame at which <paramref name="beat"/> starts.</summary>
        public long FrameOfBeat(long beat)
        {
            lock (track)
                return track.FrameOfBeat(beat);
        }

        /// <summary>When <paramref name="beat"/>'s first sample plays, in <see cref="Clock.Now"/> nanoseconds.</summary>
        public long TimeOfBeat(long beat) => TimeOfFrame(FrameOfBeat(beat));

        /// <summary>When <paramref name="frame"/> plays, in <see cref="Clock.Now"/> nanoseconds.</summary>
        public long TimeOfFrame(long frame)
        {
            lock (fitLock)
                return fit.TimeOfFrame(frame);
        }

        /// <summary>The frame playing at <paramref name="time"/>.</summary>
        public double FrameAt(long time)
        {
            lock (fitLock)
                return fit.FrameAt(time);
        }

        public AudioClockStats Stats
        {
            get
            {
                lock (fitLock)
                {
                    return new AudioClockStats(SampleRate, fit.MeasuredSampleRate, observations, fit.Rejected, fit.Resets, worstError, latencyMs, lost);
                }
            }
        }

        public void Dispose()
        {
            running = false;
            if (sampler.IsAlive)
                sampler.Join(TimeSpan.FromSeconds(1));

            Bass.StreamFree(stream);
            GC.KeepAlive(procedure);
        }

        private int render(IntPtr buffer, int length)
        {
            int floats = length / sizeof(float);
            if (renderBuffer.Length < floats)
                renderBuffer = new float[floats];

            var span = renderBuffer.AsSpan(0, floats);
            long start = Interlocked.Read(ref framesRendered);

            lock (track)
                track.Render(span, start);

            Marshal.Copy(renderBuffer, 0, buffer, floats);
            Interlocked.Add(ref framesRendered, floats / channels);
            return length;
        }

        private void sample()
        {
            while (running)
            {
                long before = Clock.Now;
                long bytes = Bass.ChannelGetPosition(stream);
                long after = Clock.Now;

                if (bytes < 0 || Bass.ChannelIsActive(stream) == PlaybackState.Stopped)
                {
                    lost = true;
                    return;
                }

                // A read that took long (preempted) can't be placed in time precisely; skip it.
                if (after - before < 50_000)
                {
                    long time = before + (after - before) / 2;
                    long frame = bytes / bytes_per_frame;

                    lock (fitLock)
                    {
                        // Prediction error of the fit so far for this new sample: how far the mapping was off.
                        if (fit.IsReady)
                        {
                            long error = Math.Abs(time - fit.TimeOfFrame(frame));
                            if (error <= AudioClockFit.OUTLIER_NANOS)
                                worstError = Math.Max(worstError, error);
                        }

                        fit.Add(time, frame);
                        observations++;
                    }
                }

                Thread.Sleep(2);
            }
        }

        /// <summary>
        /// BASS's current device is per thread. Make sure stream creation on this thread uses the device
        /// osu-framework initialised (on its audio thread), not "no sound".
        /// </summary>
        private static void selectInitialisedDevice()
        {
            for (int i = 1; Bass.GetDeviceInfo(i, out var device); i++)
            {
                if (device.IsInitialized)
                {
                    Bass.CurrentDevice = i;
                    return;
                }
            }

            throw new InvalidOperationException("No initialised audio device.");
        }
    }
}
