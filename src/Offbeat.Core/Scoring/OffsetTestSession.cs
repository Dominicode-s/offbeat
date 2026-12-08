using System;
using System.Collections.Generic;

namespace Offbeat.Core.Scoring
{
    /// <summary>What the offset test plays to the player.</summary>
    public enum OffsetTestMode
    {
        /// <summary>Clicks only, no visuals: how players play osu! (to the music). The recommended value comes from this.</summary>
        Audio,

        /// <summary>A silent visual cue: measures display and input latency. A diagnostic.</summary>
        Visual,

        /// <summary>Both cues together, like real gameplay. A diagnostic.</summary>
        Combined,
    }

    /// <summary>
    /// One run of the offset test: taps matched to beats, warm-up discarded, and the scoring rules deciding when there's
    /// enough data. Pure logic: the screen supplies the beat matching and decides what to show.
    /// </summary>
    public sealed class OffsetTestSession
    {
        private readonly TapSession taps;
        private OffsetAnalysis? analysis;
        private double progress;

        public OffsetTestSession(OffsetTestMode mode, double bpm, OffsetTestRules? rules = null)
        {
            double min = MinBpmFor(mode), max = MaxBpmFor(mode);
            if (!double.IsFinite(bpm) || bpm < min || bpm > max)
                throw new ArgumentOutOfRangeException(nameof(bpm), bpm, $"Tempo must be between {min} and {max} BPM in {mode} mode.");

            Rules = rules ?? OffsetTestRules.DEFAULT;
            Rules.Validate();
            Mode = mode;
            Bpm = bpm;
            taps = new TapSession(Rules.WarmUpTaps);
        }

        public const double MIN_BPM = 90;

        /// <summary>
        /// Audio mode's slowest tempo. An offset is trusted up to 30% of a beat (<see cref="OffsetRecommendation.IsReliable"/>):
        /// at 60 BPM that's 300 ms, so the limit becomes the one osu! itself allows (a delay of about 285 ms, after the platform
        /// offset), enough for most wireless headphones.
        /// </summary>
        public const double AUDIO_MIN_BPM = 60;
        public const double MAX_BPM = 200;

        /// <summary>
        /// Audio mode's top tempo. A tap error can only be measured to within a beat, so a delay of about a whole beat
        /// looks like a small error. Wireless audio adds 150–300 ms: at 200 BPM (300 ms beats) a 250 ms delay would read as
        /// 50 ms early and be recommended. At 120 BPM only a 350–650 ms delay can alias, which is rare.
        /// </summary>
        public const double AUDIO_MAX_BPM = 120;

        /// <summary>The fastest tempo allowed in <paramref name="mode"/>.</summary>
        public static double MaxBpmFor(OffsetTestMode mode) => mode == OffsetTestMode.Audio ? AUDIO_MAX_BPM : MAX_BPM;

        /// <summary>The slowest tempo allowed in <paramref name="mode"/>.</summary>
        public static double MinBpmFor(OffsetTestMode mode) => mode == OffsetTestMode.Audio ? AUDIO_MIN_BPM : MIN_BPM;
        public const double DEFAULT_BPM = 120;

        public OffsetTestMode Mode { get; }

        public double Bpm { get; }

        public OffsetTestRules Rules { get; }

        public double BeatIntervalNanos => 60e9 / Bpm;

        /// <summary>Warm-up taps still to come.</summary>
        public int WarmUpRemaining => taps.WarmUpRemaining;

        /// <summary>Counted taps so far.</summary>
        public int Counted => taps.Errors.Count;

        /// <summary>Counted hit errors in tap order (nanoseconds, positive = late).</summary>
        public IReadOnlyList<long> Errors => taps.Errors;

        /// <summary>The analysis of the taps so far (recomputed when a tap is added).</summary>
        public OffsetAnalysis Analysis => analysis ??= OffsetAnalysis.Analyse(taps.Errors, Rules);

        /// <summary>Whether the scoring rules say the test has enough data.</summary>
        public bool IsComplete => Analysis.ShouldStop;

        /// <summary>
        /// Progress towards the end for a neutral progress bar, 0 to 1. It never goes backwards and never depends on the hit
        /// errors' sign, so it can't tell the player that a tap was off, or which way. (The underlying estimate can dip
        /// after a stray tap; the bar just holds until it's passed again.)
        /// </summary>
        public double Progress
        {
            get
            {
                if (IsComplete)
                    return 1;

                progress = Math.Max(progress, estimateProgress());
                return progress;
            }
        }

        private double estimateProgress()
        {
            double byCap = (double)Counted / Rules.MaxTaps;
            double byMinimum = Math.Min(1, (double)Analysis.Used.Count / Rules.MinTaps);
            double byPrecision = double.IsFinite(Analysis.ConfidenceHalfWidthNanos)
                ? Math.Min(1, Rules.TargetHalfWidthNanos / Analysis.ConfidenceHalfWidthNanos)
                : 0;

            // Whichever end condition is closer: the cap, or (minimum reached and interval narrow enough).
            return Math.Clamp(Math.Max(byCap, Math.Min(byMinimum, byPrecision)), 0, 0.99);
        }

        /// <summary>Adds a tap matched to its nearest beat.</summary>
        /// <returns>Whether the tap was counted (false during warm-up, for double taps, or far from any beat).</returns>
        public bool Add(long tapTime, long beat, long beatTime)
        {
            if (IsComplete)
                return false;

            bool counted = taps.Add(tapTime, beat, beatTime, BeatIntervalNanos) != null;
            if (counted)
                analysis = null;

            return counted;
        }
    }
}
