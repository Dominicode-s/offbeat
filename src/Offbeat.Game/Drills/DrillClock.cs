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
        private readonly Metronome metronome;
        private long lastTap = long.MinValue;

        public DrillClock(Metronome metronome)
        {
            this.metronome = metronome ?? throw new ArgumentNullException(nameof(metronome));
        }

        /// <summary>The chart time of <paramref name="time"/> (<see cref="Core.Timing.Clock"/> nanoseconds).</summary>
        /// <returns>False before the metronome's clock mapping is ready.</returns>
        public bool TryGetChartTime(long time, out long chartTime)
        {
            chartTime = 0;
            if (!metronome.TryGetBeatTime(DrillPlayer.COUNT_IN_BEATS, out long origin))
                return false;

            chartTime = time - origin;
            return true;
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
