using System;

namespace Offbeat.Core.Audio
{
    /// <summary>
    /// Maps audio sample frames to <see cref="Timing.Clock"/> time, from observations of
    /// (clock time, frame being played). A least-squares line over a sliding window: its slope absorbs the
    /// audio device's clock drift (typically tens to hundreds of ppm, i.e. many milliseconds over a session),
    /// and refitting continuously keeps the mapping accurate for as long as the stream runs.
    /// </summary>
    /// <remarks>
    /// Not thread-safe: one thread adds observations and reads the fit, or callers lock.
    /// </remarks>
    public sealed class AudioClockFit
    {
        /// <summary>Observations further than this from the current fit are ignored (e.g. a sampler thread preempted mid-read).</summary>
        public const long OUTLIER_NANOS = 2_000_000;

        /// <summary>
        /// This many rejections in a row mean the mapping itself changed (the stream stalled or restarted), not that
        /// the observations are bad: the fit starts over.
        /// </summary>
        public const int RESET_AFTER_REJECTIONS = 50;

        private readonly (long Time, long Frame)[] window;
        private readonly double nominalNanosPerFrame;
        private readonly long readySpanFrames;
        private readonly long jumpFrames;
        private int start, count, rejectedInARow;

        // Fit: time = intercept + slope * (frame - frameOrigin). Origin keeps doubles precise for long streams.
        private long frameOrigin;
        private double intercept, slope;

        /// <param name="sampleRate">The stream's nominal rate, used until there's enough data to measure the real one.</param>
        /// <param name="capacity">Observations kept. At one every ~2 ms, 2000 covers ~4 s.</param>
        public AudioClockFit(int sampleRate, int capacity = 2000)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(sampleRate, 1);
            ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 2);

            window = new (long, long)[capacity];
            nominalNanosPerFrame = 1e9 / sampleRate;
            readySpanFrames = sampleRate * 2;
            jumpFrames = sampleRate / 10;
            slope = nominalNanosPerFrame;
        }

        /// <summary>
        /// Whether the observations span enough audio (two seconds) for <see cref="TimeOfFrame"/> to be accurate: with ~0.3 ms
        /// read jitter, a shorter span leaves the rate uncertain enough to misplace a beat a second ahead by a millisecond.
        /// Outliers are only rejected once ready, so a rough early fit can't lock out good data.
        /// </summary>
        public bool IsReady { get => field && count >= 16 && frameSpan() >= readySpanFrames; private set; }

        /// <summary>Observations ignored as outliers so far.</summary>
        public long Rejected { get; private set; }

        /// <summary>Times the fit started over because the mapping changed.</summary>
        public long Resets { get; private set; }

        /// <summary>The measured sample rate in frames per second of <see cref="Timing.Clock"/> time.</summary>
        public double MeasuredSampleRate => 1e9 / slope;

        /// <summary>Adds an observation: at clock time <paramref name="time"/>, frame <paramref name="frame"/> was playing.</summary>
        /// <returns>False if it was ignored (no progress since the last observation, or an outlier).</returns>
        public bool Add(long time, long frame)
        {
            if (count > 0)
            {
                long last = newest().Frame;

                // Jumped backwards by more than a tenth of a second: the stream was restarted or re-initialised.
                if (frame < last - jumpFrames)
                {
                    Resets++;
                    Reset();
                }
                // A position that hasn't advanced (stalled, or a read racing the previous one) says nothing about the rate.
                else if (frame <= last)
                {
                    return false;
                }
            }

            if (IsReady && Math.Abs(time - TimeOfFrame(frame)) > OUTLIER_NANOS)
            {
                Rejected++;
                if (++rejectedInARow < RESET_AFTER_REJECTIONS)
                    return false;

                Resets++;
                Reset();
            }

            rejectedInARow = 0;

            int index = (start + count) % window.Length;
            if (count == window.Length)
                start = (start + 1) % window.Length;
            else
                count++;

            window[index] = (time, frame);
            refit();
            return true;
        }

        /// <summary>The clock time at which <paramref name="frame"/> plays.</summary>
        public long TimeOfFrame(long frame) => (long)Math.Round(intercept + slope * (frame - frameOrigin));

        /// <summary>The (fractional) frame playing at clock time <paramref name="time"/>.</summary>
        public double FrameAt(long time) => frameOrigin + (time - intercept) / slope;

        /// <summary>Forgets all observations, e.g. after the stream restarted.</summary>
        public void Reset()
        {
            start = count = rejectedInARow = 0;
            IsReady = false;
            slope = nominalNanosPerFrame;
            intercept = 0;
            frameOrigin = 0;
        }

        private (long Time, long Frame) newest() => window[(start + count - 1) % window.Length];

        private long frameSpan() => count == 0 ? 0 : newest().Frame - window[start].Frame;

        private void refit()
        {
            var (timeOrigin, origin) = newest();
            frameOrigin = origin;

            if (count == 1)
            {
                intercept = timeOrigin;
                IsReady = true;
                return;
            }

            double sx = 0, sy = 0, sxx = 0, sxy = 0;
            for (int i = 0; i < count; i++)
            {
                var (time, frame) = window[(start + i) % window.Length];
                double x = frame - frameOrigin;
                double y = time - timeOrigin;
                sx += x;
                sy += y;
                sxx += x * x;
                sxy += x * y;
            }

            double n = count;
            double varX = sxx - sx * sx / n;

            // Until the frames span a meaningful range, keep the nominal rate and only fit the offset.
            double newSlope = varX > 0 && frameSpan() >= readySpanFrames ? (sxy - sx * sy / n) / varX : nominalNanosPerFrame;

            // A real device is within a fraction of a percent of nominal; anything else is bad data.
            if (Math.Abs(newSlope / nominalNanosPerFrame - 1) > 0.01)
                newSlope = nominalNanosPerFrame;

            slope = newSlope;
            intercept = timeOrigin + (sy - slope * sx) / n;
            IsReady = true;
        }
    }
}
