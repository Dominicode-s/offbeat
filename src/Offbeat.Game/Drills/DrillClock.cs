using System;
using Offbeat.Game.Audio;

namespace Offbeat.Game.Drills
{
    /// <summary>
    /// Chart time from the metronome's audio clock: zero is beat <see cref="DrillPlayer.COUNT_IN_BEATS"/>, the first note
    /// after the count-in. Re-read on every use, so it follows the sound card for the whole drill.
    /// </summary>
    public sealed class DrillClock
    {
        private readonly TryGetOrigin tryGetOrigin;
        private long lastTap = long.MinValue;
        private long? lastOrigin;
        private readonly long offsetNanos;

        internal delegate bool TryGetOrigin(out long origin);

        /// <param name="metronome">The metronome whose clock the chart follows.</param>
        /// <param name="offsetNanos">The player's audio offset: chart time runs this much behind the sound card, as they hear it.</param>
        public DrillClock(Metronome metronome, long offsetNanos = 0)
        {
            ArgumentNullException.ThrowIfNull(metronome);
            this.offsetNanos = offsetNanos;
            tryGetOrigin = (out long origin) => metronome.TryGetBeatTime(DrillPlayer.COUNT_IN_BEATS, out origin);
        }

        /// <summary>For tests: the origin from somewhere other than a metronome.</summary>
        internal DrillClock(TryGetOrigin tryGetOrigin, long offsetNanos = 0)
        {
            this.offsetNanos = offsetNanos;
            this.tryGetOrigin = tryGetOrigin ?? throw new ArgumentNullException(nameof(tryGetOrigin));
        }

        /// <summary>The chart time of <paramref name="time"/> (<see cref="Core.Timing.Clock"/> nanoseconds).</summary>
        /// <remarks>
        /// If the audio clock briefly can't say (it re-locks after an underrun or a glitch read), the last origin it gave is
        /// used: it's within a fraction of a millisecond, and a tap is never dropped for it.
        /// </remarks>
        /// <returns>False only before the metronome's clock mapping has ever been ready.</returns>
        public bool TryGetChartTime(long time, out long chartTime)
        {
            if (tryGetOrigin(out long origin))
                lastOrigin = origin;

            chartTime = lastOrigin is long o ? time - o - offsetNanos : 0;
            return lastOrigin != null;
        }

        /// <summary>
        /// The chart time of a tap. Never earlier than the tap before: the origin moves by fractions of a millisecond as the
        /// audio clock's fit updates, and that mustn't reorder taps that came in order.
        /// </summary>
        public bool TryGetTapTime(long time, out long chartTime)
        {
            if (!TryGetChartTime(time, out chartTime))
                return false;

            chartTime = Math.Max(chartTime, lastTap);
            lastTap = chartTime;
            return true;
        }
    }
}
