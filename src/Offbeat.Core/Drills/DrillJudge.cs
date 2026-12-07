using System;
using System.Collections.Generic;

namespace Offbeat.Core.Drills
{
    /// <summary>Which of the player's two keys a tap was (keyboard keys and mouse buttons both map to one of these).</summary>
    public enum TapKey : byte
    {
        Primary,
        Secondary,
    }

    /// <summary>A tap, in nanoseconds from the chart's start (the first note's time).</summary>
    public readonly record struct DrillTap(long TimeNanos, TapKey Key);

    /// <summary>How one note was judged.</summary>
    /// <param name="NoteIndex">The note.</param>
    /// <param name="Result">The judgement.</param>
    /// <param name="OffsetNanos">Tap time minus note time (positive is late), or null if the note passed without a tap.</param>
    /// <param name="Key">The key that hit it, if one did.</param>
    /// <param name="WrongKey">Tapped with the other key from the one the note expected.</param>
    public readonly record struct Judgement(int NoteIndex, HitResult Result, long? OffsetNanos, TapKey? Key, bool WrongKey);

    /// <summary>
    /// Judges taps against a chart the way osu! judges hit circles: each tap goes to the earliest note not yet judged; a note
    /// is missed once its 50 window has passed; a tap well before a note (but within 400 ms) is an early miss; a tap further
    /// off than that hits nothing.
    /// </summary>
    /// <remarks>
    /// Judgements depend only on the taps, in order, never on when the judge is asked: notes are only judged missed by a
    /// later tap or by <see cref="Finish"/>. So replaying a recorded tap log gives exactly the judgements of the live run.
    /// The live view asks <see cref="Snapshot"/>, which also counts notes that are overdue right now, without changing anything.
    /// </remarks>
    public sealed class DrillJudge
    {
        /// <summary>
        /// Taps further than this from the chart's start are refused: no drill is that long, and it keeps every subtraction
        /// far from overflow, whatever a (possibly hostile) log contains.
        /// </summary>
        public const long MAX_ABS_TAP_NANOS = 24L * 60 * 60 * 1_000_000_000;

        /// <summary>
        /// The most taps a chart records; later ones are ignored. Far more than any chart has notes (for overtapping and
        /// speed tests), and what a stored log may hold, so a run that was played can always be loaded.
        /// </summary>
        public const int MAX_TAPS = 20_000;

        private readonly List<Judgement> judgements = new List<Judgement>();
        private readonly List<DrillTap> taps = new List<DrillTap>();
        private readonly bool strictKeys;
        private int next;
        private int combo, maxCombo, great, ok, meh, miss, wrongKeys, strays;
        private double sum, sumOfSquares;
        private int hits;

        public DrillJudge(DrillChart chart, HitWindows windows)
        {
            Chart = chart ?? throw new ArgumentNullException(nameof(chart));
            Windows = windows ?? throw new ArgumentNullException(nameof(windows));
            strictKeys = chart.Spec is AlternateCheckDrill { Strict: true };
        }

        public DrillChart Chart { get; }

        public HitWindows Windows { get; }

        /// <summary>Every note judged so far, in note order.</summary>
        public IReadOnlyList<Judgement> Judgements => judgements;

        /// <summary>Every tap, in order: the log a run is replayed and re-scored from.</summary>
        public IReadOnlyList<DrillTap> Taps => taps;

        /// <summary>Whether every note has been judged.</summary>
        public bool IsComplete => next >= Chart.Notes.Count;

        /// <summary>Judges a tap.</summary>
        /// <returns>The judgement it made, or null if it hit nothing.</returns>
        /// <exception cref="ArgumentException">
        /// The tap is earlier than the one before (taps must come in time order), its key isn't one of the two, or its time
        /// is beyond <see cref="MAX_ABS_TAP_NANOS"/>.
        /// </exception>
        public Judgement? Tap(DrillTap tap)
        {
            if (tap.TimeNanos is < -MAX_ABS_TAP_NANOS or > MAX_ABS_TAP_NANOS)
                throw new ArgumentException("Tap time out of range.", nameof(tap));
            if (tap.Key is not (TapKey.Primary or TapKey.Secondary))
                throw new ArgumentException("Unknown key.", nameof(tap));

            if (taps.Count > 0 && tap.TimeNanos < taps[^1].TimeNanos)
                throw new ArgumentException("Taps must be in time order.", nameof(tap));

            if (taps.Count >= MAX_TAPS)
                return null;

            taps.Add(tap);
            missPassed(tap.TimeNanos);

            if (IsComplete)
            {
                strays++;
                return null;
            }

            var note = Chart.Notes[next];
            long offset = tap.TimeNanos - note.TimeNanos;

            if (Windows.ResultFor(offset) is not HitResult result)
            {
                // Far too early for the next note: osu! ignores it.
                strays++;
                return null;
            }

            bool wrongKey = note.Key switch
            {
                KeyRole.Primary => tap.Key != TapKey.Primary,
                KeyRole.Secondary => tap.Key != TapKey.Secondary,
                _ => false,
            };

            if (wrongKey && strictKeys)
                result = HitResult.Miss;

            return judge(new Judgement(next, result, offset, tap.Key, wrongKey));
        }

        /// <summary>Judges every remaining note a miss: the drill is over.</summary>
        public void Finish()
        {
            while (!IsComplete)
                judge(new Judgement(next, HitResult.Miss, null, null, false));
        }

        /// <summary>
        /// The stats as they stand at <paramref name="nowNanos"/>: notes whose 50 window has already passed count as missed,
        /// though they're only judged when the next tap comes. Changes nothing.
        /// </summary>
        public DrillStats Snapshot(long nowNanos)
        {
            int overdue = 0;
            for (int i = next; i < Chart.Notes.Count && !Windows.CanBeHit(nowNanos - Chart.Notes[i].TimeNanos); i++)
                overdue++;

            return stats(overdue);
        }

        /// <summary>The stats of the notes judged so far.</summary>
        public DrillStats Stats => stats(0);

        /// <summary>Judges a whole recorded run: what the server does to re-score one.</summary>
        public static DrillJudge Replay(DrillChart chart, HitWindows windows, IEnumerable<DrillTap> taps)
        {
            var judge = new DrillJudge(chart, windows);
            foreach (var tap in taps)
                judge.Tap(tap);
            judge.Finish();
            return judge;
        }

        private void missPassed(long now)
        {
            while (!IsComplete && !Windows.CanBeHit(now - Chart.Notes[next].TimeNanos))
                judge(new Judgement(next, HitResult.Miss, null, null, false));
        }

        private Judgement judge(Judgement j)
        {
            judgements.Add(j);
            next++;

            switch (j.Result)
            {
                case HitResult.Great: great++; break;
                case HitResult.Ok: ok++; break;
                case HitResult.Meh: meh++; break;
                default: miss++; break;
            }

            if (j.WrongKey)
                wrongKeys++;

            if (j.Result == HitResult.Miss)
            {
                combo = 0;
            }
            else
            {
                combo++;
                maxCombo = Math.Max(maxCombo, combo);

                // Hit errors for the unstable rate: hits only, as osu! does.
                double ms = j.OffsetNanos!.Value / 1e6;
                hits++;
                sum += ms;
                sumOfSquares += ms * ms;
            }

            return j;
        }

        private DrillStats stats(int overdue)
        {
            int judged = judgements.Count + overdue;
            double accuracy = judged == 0 ? 1 : (300.0 * great + 100.0 * ok + 50.0 * meh) / (300.0 * judged);
            double mean = hits == 0 ? 0 : sum / hits;
            double variance = hits == 0 ? 0 : Math.Max(0, sumOfSquares / hits - mean * mean);

            return new DrillStats(
                Great: great,
                Ok: ok,
                Meh: meh,
                Miss: miss + overdue,
                Combo: overdue > 0 ? 0 : combo,
                MaxCombo: maxCombo,
                Accuracy: accuracy,
                MeanErrorMs: mean,
                UnstableRate: 10 * Math.Sqrt(variance),
                WrongKeys: wrongKeys,
                StrayTaps: strays,
                Taps: taps.Count);
        }
    }

    /// <summary>A drill's running totals.</summary>
    /// <param name="Great">300s.</param>
    /// <param name="Ok">100s.</param>
    /// <param name="Meh">50s.</param>
    /// <param name="Miss">Misses.</param>
    /// <param name="Combo">Hits since the last miss.</param>
    /// <param name="MaxCombo">The longest combo.</param>
    /// <param name="Accuracy">osu!'s accuracy: (300 × 300s + 100 × 100s + 50 × 50s) / (300 × notes judged), from 0 to 1.</param>
    /// <param name="MeanErrorMs">Mean hit error of the hits; positive is late.</param>
    /// <param name="UnstableRate">osu!'s unstable rate: 10 × the standard deviation of the hits' errors in ms.</param>
    /// <param name="WrongKeys">Notes tapped with the other key from the one expected.</param>
    /// <param name="StrayTaps">Taps that hit no note.</param>
    /// <param name="Taps">All taps.</param>
    public readonly record struct DrillStats(
        int Great,
        int Ok,
        int Meh,
        int Miss,
        int Combo,
        int MaxCombo,
        double Accuracy,
        double MeanErrorMs,
        double UnstableRate,
        int WrongKeys,
        int StrayTaps,
        int Taps);
}
