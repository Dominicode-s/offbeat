using System.Collections.Generic;

namespace Offbeat.Core.Input
{
    /// <summary>
    /// Supplies key and button events with precise timestamps, independent of the frame rate.
    /// </summary>
    public interface ITimedInputSource
    {
        /// <summary>
        /// Appends every event received since the last call to <paramref name="into"/>, oldest first.
        /// Must only be called from one thread.
        /// </summary>
        void Drain(List<TimedInputEvent> into);

        TimedInputStats Stats { get; }
    }

    /// <summary>Used where no precise input is available (tests, unsupported platforms).</summary>
    public sealed class NullTimedInputSource : ITimedInputSource
    {
        public static readonly NullTimedInputSource INSTANCE = new NullTimedInputSource();

        public void Drain(List<TimedInputEvent> into)
        {
        }

        public TimedInputStats Stats => default;
    }
}
