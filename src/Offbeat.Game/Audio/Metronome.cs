using System;
using System.Runtime.InteropServices;
using System.Threading;
using ManagedBass;
using Offbeat.Core.Audio;
using Offbeat.Core.Timing;

namespace Offbeat.Game.Audio
{
    /// <summary>Health and accuracy of the audio clock, for the debug screen.</summary>
    /// <param name="Device">The BASS output device name.</param>
    /// <param name="SampleRate">The stream's nominal rate.</param>
    /// <param name="MeasuredSampleRate">Its rate measured against <see cref="Clock"/> over the last few seconds. Differences of tens of ppm from nominal are within measurement noise.</param>
    /// <param name="Observations">Position reads used.</param>
    /// <param name="Rejected">Reads ignored as outliers.</param>
    /// <param name="Resets">Times the mapping changed (e.g. an audio underrun) and the fit started over.</param>
    /// <param name="WorstBiasNanos">
    /// The largest systematic error of the mapping seen so far: how far the fit's predictions were from the average of the
    /// last 200 reads (~0.4 s). This is the drift that matters for beat times; single-read jitter averages out.
    /// </param>
    /// <param name="WorstReadErrorNanos">The largest difference between one position read and the prediction for it (read jitter, ~0.3 ms sd).</param>
    /// <param name="BassLatencyMs">
    /// BASS's figure for how long a newly started channel takes to be heard. Informational only: the playback position is
    /// already adjusted for BASS's own buffering, so this must not be added to beat times. The real output latency
    /// (Windows audio engine, driver, DAC, headphones) is what the offset test measures.
    /// </param>
    /// <param name="BufferedMs">Audio rendered into the stream but not yet played (smoothed): the real depth of BASS's and the device's buffering ahead of the playback position.</param>
    /// <param name="Lost">The stream stopped unexpectedly (e.g. the device was freed); the host recreates it.</param>
    public readonly record struct AudioClockStats(
        string Device,
        int SampleRate,
        double MeasuredSampleRate,
        long Observations,
        long Rejected,
        long Resets,
        long WorstBiasNanos,
        long WorstReadErrorNanos,
        int BassLatencyMs,
        double BufferedMs,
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
        public const double MIN_BPM = 20;
        public const double MAX_BPM = 1000;

        /// <summary>Shortest lead-in: comfortably more than one BASS update (5 ms) plus the device buffer (10 ms).</summary>
        public static readonly TimeSpan MIN_LEAD_IN = TimeSpan.FromMilliseconds(50);

        private const int channels = 2;
        private const int bytes_per_frame = channels * sizeof(float);
        private const int bias_window = 200;

        private readonly int stream;
        private readonly StreamProcedure procedure; // kept alive: BASS holds a native pointer to it
        private readonly ClickTrack track;
        private readonly AudioClockFit fit;
        private readonly object fitLock = new object();
        private readonly Thread sampler;
        private readonly int bassLatencyMs;
        private readonly string device;

        // Sized for a full second of audio so the callback never allocates.
        private readonly float[] renderBuffer;
        private long framesRendered; // only changed under lock(track)

        private readonly long[] recentResiduals = new long[bias_window];
        private int residualCount, residualIndex;
        private long residualSum;
        private long observations, worstBias, worstReadError;
        private double bufferedFrames = -1;
        private volatile bool running = true, lost, disposed;

        private Metronome(int stream, int sampleRate, StreamProcedure procedure, ClickTrack track, int bassLatencyMs, string device)
        {
            this.stream = stream;
            this.procedure = procedure;
            this.track = track;
            this.bassLatencyMs = bassLatencyMs;
            this.device = device;
            SampleRate = sampleRate;
            renderBuffer = new float[sampleRate * channels];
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
                    return fit.IsReady && !lost && !disposed;
            }
        }

        /// <summary>
        /// Creates the metronome on the BASS device osu-framework is using. Silent until <see cref="Start"/>.
        /// </summary>
        /// <param name="deviceName">
        /// osu-framework's selected device (<c>AudioManager.AudioDevice</c>); empty for the system default.
        /// </param>
        /// <exception cref="InvalidOperationException">That device isn't initialised (yet), or the stream couldn't be created.</exception>
        public static Metronome Create(string deviceName)
        {
            string name = selectDevice(deviceName);

            if (!Bass.GetInfo(out var info))
                throw new InvalidOperationException($"BASS_GetInfo failed: {Bass.LastError}");

            int sampleRate = info.SampleRate > 0 ? info.SampleRate : 48000;
            var track = new ClickTrack(sampleRate, channels);
            Metronome? metronome = null;

            // The callback can't reference the instance before it exists, so route through a local. It's assigned
            // before ChannelPlay, so the callback never sees null.
            StreamProcedure procedure = (handle, buffer, length, user) => metronome!.render(buffer, length);

            int stream = Bass.CreateStream(sampleRate, channels, BassFlags.Float, procedure);
            if (stream == 0)
                throw new InvalidOperationException($"BASS_StreamCreate failed: {Bass.LastError}");

            try
            {
                // Matching the device rate avoids resampling. No playback buffering: data is requested just in time,
                // which keeps the lead-in short.
                Bass.ChannelSetAttribute(stream, ChannelAttribute.Buffer, 0);
                metronome = new Metronome(stream, sampleRate, procedure, track, info.Latency, name);

                if (!Bass.ChannelPlay(stream))
                    throw new InvalidOperationException($"BASS_ChannelPlay failed: {Bass.LastError}");

                metronome.sampler.Start();
                return metronome;
            }
            catch
            {
                Bass.StreamFree(stream);
                throw;
            }
        }

        /// <summary>Playback volume, 0 to 1.</summary>
        public double Volume
        {
            get => Bass.ChannelGetAttribute(stream, ChannelAttribute.Volume);
            set => Bass.ChannelSetAttribute(stream, ChannelAttribute.Volume, Math.Clamp(value, 0, 1));
        }

        /// <summary>
        /// Starts clicking at <paramref name="bpm"/>. Beat 0 sounds after <paramref name="leadIn"/> (at least
        /// <see cref="MIN_LEAD_IN"/>) beyond the audio already rendered, so it's never scheduled into the past.
        /// </summary>
        /// <returns>The frame of beat 0.</returns>
        public long Start(double bpm, TimeSpan leadIn, int accentEvery = 4)
        {
            if (!double.IsFinite(bpm) || bpm < MIN_BPM || bpm > MAX_BPM)
                throw new ArgumentOutOfRangeException(nameof(bpm), bpm, $"BPM must be between {MIN_BPM} and {MAX_BPM}.");
            ArgumentOutOfRangeException.ThrowIfNegative(accentEvery);

            if (leadIn < MIN_LEAD_IN)
                leadIn = MIN_LEAD_IN;

            lock (track)
            {
                // Every start clicks: a caller that muted the beats (a drill) mustn't leave the next one silent.
                track.BeatGain = 1;
                track.FramesPerBeat = SampleRate * 60.0 / bpm;
                track.AccentEvery = accentEvery;
                // framesRendered only changes under this lock, so beat 0 can't land in a chunk being rendered right now.
                track.FirstBeatFrame = framesRendered + (long)(leadIn.TotalSeconds * SampleRate);
                return track.FirstBeatFrame;
            }
        }

        /// <summary>Loudness of the beat clicks, 0 to 1, leaving hit sounds as they are. Back to 1 on every <see cref="Start"/>.</summary>
        public float BeatVolume
        {
            get
            {
                lock (track)
                    return track.BeatGain;
            }
            set
            {
                lock (track)
                    track.BeatGain = Math.Clamp(value, 0, 1);
            }
        }

        /// <summary>Plays the hit sound as soon as possible: from the next audio rendered.</summary>
        public void PlayHit()
        {
            lock (track)
                track.PlayHit(framesRendered);
        }

        public void Stop()
        {
            lock (track)
                track.FirstBeatFrame = long.MaxValue;
        }

        public bool IsRunning
        {
            get
            {
                lock (track)
                    return track.FirstBeatFrame != long.MaxValue;
            }
        }

        /// <summary>
        /// When <paramref name="beat"/>'s first sample plays, in <see cref="Clock.Now"/> nanoseconds.
        /// </summary>
        /// <returns>False if the metronome isn't running or the clock mapping isn't ready yet.</returns>
        public bool TryGetBeatTime(long beat, out long time)
        {
            long frame;

            lock (track)
            {
                if (track.FirstBeatFrame == long.MaxValue || beat < 0)
                {
                    time = 0;
                    return false;
                }

                frame = track.FrameOfBeat(beat);
            }

            return TryGetFrameTime(frame, out time);
        }

        /// <summary>When <paramref name="frame"/> plays, in <see cref="Clock.Now"/> nanoseconds.</summary>
        /// <returns>False if the clock mapping isn't ready yet.</returns>
        public bool TryGetFrameTime(long frame, out long time)
        {
            lock (fitLock)
            {
                // A lost or disposed stream's mapping is frozen: answering from it would score taps against a dead beat.
                if (!fit.IsReady || lost || disposed)
                {
                    time = 0;
                    return false;
                }

                time = fit.TimeOfFrame(frame);
                return true;
            }
        }

        /// <summary>The nearest beat to <paramref name="time"/> and its time, if running and ready.</summary>
        public bool TryGetNearestBeat(long time, out long beat, out long beatTime)
        {
            beat = 0;
            beatTime = 0;

            double frame;
            lock (fitLock)
            {
                if (!fit.IsReady || lost || disposed)
                    return false;

                frame = fit.FrameAt(time);
            }

            lock (track)
            {
                if (track.FirstBeatFrame == long.MaxValue)
                    return false;

                beat = Math.Max(0, (long)Math.Round((frame - track.FirstBeatFrame) / track.FramesPerBeat));
            }

            return TryGetBeatTime(beat, out beatTime);
        }

        public AudioClockStats Stats
        {
            get
            {
                lock (fitLock)
                {
                    return new AudioClockStats(device, SampleRate, fit.MeasuredSampleRate, observations, fit.Rejected, fit.Resets,
                        worstBias, worstReadError, bassLatencyMs, bufferedFrames < 0 ? 0 : bufferedFrames * 1000 / SampleRate, lost);
                }
            }
        }

        public void Dispose()
        {
            disposed = true;
            running = false;
            if (sampler.IsAlive)
                sampler.Join(TimeSpan.FromSeconds(1));

            // Waits for a callback in progress to finish.
            Bass.StreamFree(stream);
            GC.KeepAlive(procedure);
        }

        private int render(IntPtr buffer, int length)
        {
            int floats = Math.Min(length / sizeof(float), renderBuffer.Length);
            var span = renderBuffer.AsSpan(0, floats);

            lock (track)
            {
                track.Render(span, framesRendered);
                framesRendered += floats / channels;
            }

            Marshal.Copy(renderBuffer, 0, buffer, floats);
            return floats * sizeof(float);
        }

        private void sample()
        {
            long firstFrame = -1;
            bool advancing = false;

            while (running)
            {
                long before = Clock.Now;
                long bytes = Bass.ChannelGetPosition(stream);
                long after = Clock.Now;

                // Anything but playing (stopped, or paused because the device went away) means the mapping is dead: a
                // frozen position would otherwise just be ignored as "not advancing" and leave a stale fit looking ready.
                var state = Bass.ChannelIsActive(stream);
                if (bytes < 0 || (state != PlaybackState.Playing && state != PlaybackState.Stalled))
                {
                    lost = true;
                    return;
                }

                long frame = bytes / bytes_per_frame;

                // Right after ChannelPlay the position sits at its first value for tens of milliseconds before it starts
                // advancing; a read from then would anchor the fit to a time when that frame wasn't actually playing.
                if (!advancing)
                {
                    if (firstFrame < 0)
                        firstFrame = frame;
                    advancing = frame != firstFrame;
                }

                // A read that took long (preempted) can't be placed in time precisely; skip it.
                if (advancing && after - before < 50_000)
                {
                    long rendered;
                    lock (track)
                        rendered = framesRendered;

                    lock (fitLock)
                    {
                        // Smoothed over ~100 reads: rendering happens in chunks, so the instantaneous figure saws up and down.
                        double depth = rendered - frame;
                        bufferedFrames = bufferedFrames < 0 ? depth : bufferedFrames + (depth - bufferedFrames) / 100;
                    }

                    observe(before + (after - before) / 2, frame);
                }

                Thread.Sleep(2);
            }
        }

        private void observe(long time, long frame)
        {
            lock (fitLock)
            {
                if (fit.IsReady)
                {
                    long residual = time - fit.TimeOfFrame(frame);

                    if (Math.Abs(residual) <= AudioClockFit.OUTLIER_NANOS)
                    {
                        worstReadError = Math.Max(worstReadError, Math.Abs(residual));

                        if (residualCount == bias_window)
                            residualSum -= recentResiduals[residualIndex];
                        else
                            residualCount++;

                        recentResiduals[residualIndex] = residual;
                        residualSum += residual;
                        residualIndex = (residualIndex + 1) % bias_window;

                        if (residualCount == bias_window)
                            worstBias = Math.Max(worstBias, Math.Abs(residualSum / bias_window));
                    }
                }

                long resetsBefore = fit.Resets;
                if (fit.Add(time, frame))
                    observations++;

                // After a reset the old residuals describe a different mapping.
                if (fit.Resets != resetsBefore)
                    residualCount = residualIndex = 0;
                residualSum = residualCount == 0 ? 0 : residualSum;
            }
        }

        /// <summary>
        /// BASS's current device is per thread: point this thread at the device osu-framework is using.
        /// </summary>
        /// <remarks>
        /// Mirrors osu-framework's choice: the selected device if it's present, else BASS's "Default" device (the
        /// framework falls back silently, without changing its setting). Matching by name matters because the framework
        /// never frees a device it switched away from, so "the first initialised device" can be stale.
        /// </remarks>
        /// <returns>The device's name.</returns>
        private static string selectDevice(string deviceName)
        {
            const string default_device = "Default";

            if (!string.IsNullOrEmpty(deviceName) && deviceName != default_device)
            {
                int named = find(deviceName, out var info);

                if (named > 0 && info.IsEnabled)
                {
                    // Present: the framework is (or will shortly be) using it.
                    if (!info.IsInitialized)
                        throw new InvalidOperationException($"Audio device '{deviceName}' isn't initialised yet.");

                    Bass.CurrentDevice = named;
                    return info.Name;
                }

                // Missing or disabled (e.g. unplugged): the framework has fallen back to the default device.
            }

            int index = find(default_device, out var fallback);
            if (index <= 0 || !fallback.IsInitialized)
                throw new InvalidOperationException("The default audio device isn't initialised (yet).");

            Bass.CurrentDevice = index;
            return fallback.Name;
        }

        private static int find(string name, out DeviceInfo info)
        {
            for (int i = 1; Bass.GetDeviceInfo(i, out info); i++)
            {
                if (info.Name == name)
                    return i;
            }

            info = default;
            return -1;
        }
    }
}
