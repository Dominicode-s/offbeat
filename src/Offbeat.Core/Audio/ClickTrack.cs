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
        private readonly float[] hit;
        private readonly int channels;

        /// <summary>Start frames of hit sounds still playing (or about to). Few at a time: oldest dropped when full.</summary>
        private readonly long[] hits = new long[MAX_HITS];
        private int hitCount;

        /// <summary>The most hit sounds sounding at once.</summary>
        public const int MAX_HITS = 16;

        /// <param name="sampleRate">Stream sample rate.</param>
        /// <param name="channels">Interleaved channels to write (the click is the same on all).</param>
        public ClickTrack(int sampleRate, int channels = 2)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(sampleRate, 8000);
            ArgumentOutOfRangeException.ThrowIfLessThan(channels, 1);

            this.channels = channels;
            click = ClickSound.Create(sampleRate, frequency: 1500, gain: 0.5f);
            accentClick = ClickSound.Create(sampleRate, frequency: 2200, gain: 0.7f);
            hit = ClickSound.Create(sampleRate, frequency: 900, gain: 0.45f, lengthSeconds: 0.04, decaySeconds: 0.008);
        }

        /// <summary>Loudness of the beat clicks, 0 to 1 (hit sounds aren't affected).</summary>
        public float BeatGain { get; set; } = 1;

        /// <summary>Plays the hit sound from <paramref name="frame"/> (the next frame to be rendered, for "now").</summary>
        public void PlayHit(long frame)
        {
            if (hitCount == MAX_HITS)
            {
                Array.Copy(hits, 1, hits, 0, MAX_HITS - 1);
                hitCount--;
            }

            hits[hitCount++] = frame;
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

            int frames = buffer.Length / channels;
            long endFrame = startFrame + frames;

            renderHits(buffer, startFrame, endFrame);

            if (FirstBeatFrame == long.MaxValue || FramesPerBeat <= 0 || BeatGain <= 0)
                return;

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

                mix(buffer, sound, beatFrame, from, to, startFrame, BeatGain);
            }
        }

        private void renderHits(Span<float> buffer, long startFrame, long endFrame)
        {
            int kept = 0;

            for (int i = 0; i < hitCount; i++)
            {
                long start = hits[i];
                long from = Math.Max(start, startFrame);
                long to = Math.Min(start + hit.Length, endFrame);

                if (from < to)
                    mix(buffer, hit, start, from, to, startFrame, 1);

                // Keep it while it has more to play.
                if (start + hit.Length > endFrame)
                    hits[kept++] = start;
            }

            hitCount = kept;
        }

        private void mix(Span<float> buffer, float[] sound, long soundStart, long from, long to, long startFrame, float gain)
        {
            for (long f = from; f < to; f++)
            {
                float s = sound[f - soundStart] * gain;
                int offset = (int)(f - startFrame) * channels;
                for (int c = 0; c < channels; c++)
                    buffer[offset + c] += s;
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
