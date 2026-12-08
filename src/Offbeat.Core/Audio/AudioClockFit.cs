using System;

namespace Offbeat.Core.Audio
{
    /// <summary>
    /// Maps audio sample frames to <see cref="Timing.Clock"/> time, from observations of
    /// (clock time, frame being played). A least-squares line over a sliding window: its slope absorbs the
    /// audio device's clock drift, and refitting continuously keeps the mapping accurate for as long as the stream runs.
    /// </summary>
    /// <remarks>
    /// Not thread-safe: one thread adds observations and reads the fit, or callers lock.
    /// </remarks>
    public sealed class AudioClockFit
    {
        /// <summary>Observations further than this from the current fit are ignored (e.g. a sampler thread preempted mid-read).</summary>
        public const long OUTLIER_NANOS = 2_000_000;

        /// <summary>
        /// This many rejections in a row: the fit is suspect and reports not ready (a real step in the mapping may be
        /// starting, e.g. an audio underrun), until an observation agrees with it again.
        /// </summary>
        public const int SUSPECT_AFTER_REJECTIONS = 3;

        /// <summary>
        /// This many rejections in a row mean the mapping itself changed (the stream stalled or restarted), not that
        /// the observations are bad: the fit starts over.
        /// </summary>
        public const int RESET_AFTER_REJECTIONS = 50;

        /// <summary>Largest believable difference between the measured and nominal rate (1000 ppm).</summary>
        public const double MAX_RATE_ERROR = 0.001;

        /// <summary>Observations needed before a fit with an already-known rate is ready again after a reset.</summary>
        public const int MIN_OBSERVATIONS = 16;

        private readonly (long Time, long Frame)[] window;
        private readonly double nominalNanosPerFrame;
        private readonly long readySpanFrames;
        private readonly long jumpFrames;
        private int start, count, rejectedInARow;
        private bool fitted;

        // The rate measured before a reset. An underrun or restart shifts the mapping but doesn't change the device's
        // clock rate, so the fit can recover with only the offset to find.
        private double? knownSlope;

        // Fit: time = intercept + slope * (frame - frameOrigin). Origin keeps doubles precise for long streams.
        private long frameOrigin;
        private double intercept, slope;

        /// <param name="sampleRate">The stream's nominal rate, used until there's enough data to measure the real one.</param>
        /// <param name="capacity">Observations kept. At one every ~2 ms, 2000 covers ~4 s (it must cover the 2 s needed to measure the rate).</param>
        public AudioClockFit(int sampleRate, int capacity = 2000)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(sampleRate, 1);
            ArgumentOutOfRangeException.ThrowIfLessThan(capacity, MIN_OBSERVATIONS);

            window = new (long, long)[capacity];
            nominalNanosPerFrame = 1e9 / sampleRate;
            readySpanFrames = sampleRate * 2L;
            jumpFrames = sampleRate / 10;
            slope = nominalNanosPerFrame;
        }

        /// <summary>
        /// Whether <see cref="TimeOfFrame"/> can be trusted: the rate has been measured over two seconds of audio (with
        /// ~0.3 ms read jitter, a shorter span leaves it uncertain enough to misplace a beat a second ahead by a
        /// millisecond) or carried over from before a reset, and recent observations agree with the fit.
        /// </summary>
        public bool IsReady => isEstablished && rejectedInARow < SUSPECT_AFTER_REJECTIONS;

        /// <summary>Observations ignored as outliers so far.</summary>
        public long Rejected { get; private set; }

        /// <summary>Times the fit started over because the mapping changed.</summary>
        public long Resets { get; private set; }

        /// <summary>The measured sample rate in frames per second of <see cref="Timing.Clock"/> time.</summary>
        public double MeasuredSampleRate => 1e9 / slope;

        /// <summary>Enough data that observations far from the fit are outliers rather than the fit being rough.</summary>
        private bool isEstablished => fitted && count >= MIN_OBSERVATIONS && (rateMeasured || knownSlope.HasValue);

        private bool rateMeasured => frameSpan() >= readySpanFrames;

        /// <summary>Adds an observation: at clock time <paramref name="time"/>, frame <paramref name="frame"/> was playing.</summary>
        /// <returns>False if it was ignored (no progress since the last observation, or an outlier).</returns>
        public bool Add(long time, long frame)
        {
            if (count > 0)
            {
                long last = newest().Frame;

                // Jumped backwards by more than a tenth of a second: the stream was restarted or re-initialised.
                if (frame < last - jumpFrames)
                    restart();
                // A position that hasn't advanced (stalled, or a read racing the previous one) says nothing about the rate.
                else if (frame <= last)
                    return false;
            }

            if (isEstablished && Math.Abs(time - TimeOfFrame(frame)) > OUTLIER_NANOS)
            {
                Rejected++;
                if (++rejectedInARow < RESET_AFTER_REJECTIONS)
                    return false;

                restart();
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

        /// <summary>Forgets everything, including the measured rate (e.g. a different device).</summary>
        public void Reset()
        {
            clear();
            knownSlope = null;
            slope = nominalNanosPerFrame;
        }

        /// <summary>Starts over after the mapping changed on the same device: keeps the measured rate if there was one.</summary>
        private void restart()
        {
            Resets++;
            if (rateMeasured)
                knownSlope = slope;
            clear();
        }

        private void clear()
        {
            start = count = rejectedInARow = 0;
            fitted = false;
            intercept = 0;
            frameOrigin = 0;
        }

        private (long Time, long Frame) newest() => window[(start + count - 1) % window.Length];

        private long frameSpan() => count == 0 ? 0 : newest().Frame - window[start].Frame;

        private void refit()
        {
            var (timeOrigin, origin) = newest();
            frameOrigin = origin;
            fitted = true;

            if (count == 1)
            {
                intercept = timeOrigin;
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

            // Measure the rate once the frames span enough audio; until then use the rate from before a reset, or nominal.
            double newSlope = varX > 0 && rateMeasured ? (sxy - sx * sy / n) / varX : knownSlope ?? nominalNanosPerFrame;

            // Real devices are within a few hundred ppm of nominal. A larger difference means the window contains a step
            // (e.g. a glitch during the first two seconds) rather than a rate: don't believe it, and above all don't carry
            // it over a restart, where it would keep the fit restarting for the rest of the session.
            if (Math.Abs(newSlope / nominalNanosPerFrame - 1) > MAX_RATE_ERROR)
                newSlope = nominalNanosPerFrame;

            slope = newSlope;
            intercept = timeOrigin + (sy - slope * sx) / n;
        }
    }
}
