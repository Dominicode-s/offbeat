using System;

namespace Offbeat.Core.Audio
{
    /// <summary>
    /// Renders metronome clicks into an interleaved float buffer, each starting exactly on its scheduled sample
    /// frame. Beat positions are computed from the beat index (never accumulated), so there is no rounding drift
    /// however long it runs.
    /// </summary>
    public sealed class ClickTrack
    {
        private readonly float[] click;
        private readonly float[] accentClick;
        private readonly int channels;

        /// <param name="sampleRate">Stream sample rate.</param>
        /// <param name="channels">Interleaved channels to write (the click is the same on all).</param>
        public ClickTrack(int sampleRate, int channels = 2)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(sampleRate, 8000);
            ArgumentOutOfRangeException.ThrowIfLessThan(channels, 1);

            this.channels = channels;
            click = ClickSound.Create(sampleRate, frequency: 1500, gain: 0.5f);
            accentClick = ClickSound.Create(sampleRate, frequency: 2200, gain: 0.7f);
        }

        /// <summary>Frame of beat 0. Beats before it are silent.</summary>
        public long FirstBeatFrame { get; set; } = long.MaxValue;

        /// <summary>Frames between beats; fractional values are fine.</summary>
        public double FramesPerBeat { get; set; } = 1;

        /// <summary>Every n-th beat (starting with beat 0) uses the accent click. 0 for no accents.</summary>
        public int AccentEvery { get; set; } = 4;

        /// <summary>Length of one click in frames.</summary>
        public int ClickLength => Math.Max(click.Length, accentClick.Length);

        /// <summary>The first frame of beat <paramref name="beat"/>.</summary>
        public long FrameOfBeat(long beat) => FirstBeatFrame + (long)Math.Round(beat * FramesPerBeat);

        /// <summary>
        /// Overwrites <paramref name="buffer"/> (interleaved, <c>channels</c> floats per frame) with the clicks that
        /// sound during frames <paramref name="startFrame"/> onwards.
        /// </summary>
        public void Render(Span<float> buffer, long startFrame)
        {
            buffer.Clear();

            if (FirstBeatFrame == long.MaxValue || FramesPerBeat <= 0)
                return;

            int frames = buffer.Length / channels;
            long endFrame = startFrame + frames;

            // First beat whose click could still be sounding at startFrame.
            long beat = Math.Max(0, (long)Math.Floor((startFrame - ClickLength - FirstBeatFrame) / FramesPerBeat));

            for (; ; beat++)
            {
                long beatFrame = FrameOfBeat(beat);
                if (beatFrame >= endFrame)
                    break;

                var sound = AccentEvery > 0 && beat % AccentEvery == 0 ? accentClick : click;
                long from = Math.Max(beatFrame, startFrame);
                long to = Math.Min(beatFrame + sound.Length, endFrame);

                for (long f = from; f < to; f++)
                {
                    float s = sound[f - beatFrame];
                    int offset = (int)(f - startFrame) * channels;
                    for (int c = 0; c < channels; c++)
                        buffer[offset + c] += s;
                }
            }
        }
    }

    /// <summary>
    /// Synthesises the click: a short tone burst with an exponential decay. It uses a cosine so the very first
    /// sample is at full amplitude: the onset is exactly the scheduled frame, not a fraction of a cycle later.
    /// </summary>
    public static class ClickSound
    {
        public static float[] Create(int sampleRate, double frequency, float gain, double lengthSeconds = 0.03, double decaySeconds = 0.005)
        {
            var samples = new float[(int)(sampleRate * lengthSeconds)];
            for (int i = 0; i < samples.Length; i++)
            {
                double t = (double)i / sampleRate;
                samples[i] = (float)(gain * Math.Cos(2 * Math.PI * frequency * t) * Math.Exp(-t / decaySeconds));
            }

            return samples;
        }
    }
}
