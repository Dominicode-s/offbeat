using System;
using System.Collections.Generic;
using Offbeat.Core.Input;
using osu.Framework.Graphics;

namespace Offbeat.Game.Input
{
    /// <summary>
    /// Drains the precise input source every update, so its queue never fills up, and hands the events to
    /// whatever is listening (drill runners, the debug screen).
    /// </summary>
    /// <remarks>
    /// Events from before a listener subscribes are discarded, so a session never starts with stale menu input.
    /// </remarks>
    public partial class TimedInputPump : Component
    {
        private readonly ITimedInputSource source;
        private readonly List<TimedInputEvent> frame = new List<TimedInputEvent>();

        public TimedInputPump(ITimedInputSource source)
        {
            this.source = source;
        }

        /// <summary>Raised on the update thread for each event, oldest first.</summary>
        public event Action<TimedInputEvent>? EventReceived;

        /// <summary>The events drained in the most recent update.</summary>
        public IReadOnlyList<TimedInputEvent> FrameEvents => frame;

        public TimedInputStats Stats => source.Stats;

        /// <summary>Whether a precise (raw input) source is active, rather than the null fallback.</summary>
        public bool IsPrecise => source is not NullTimedInputSource;

        protected override void Update()
        {
            base.Update();

            frame.Clear();
            source.Drain(frame);

            var handler = EventReceived;
            if (handler == null)
                return;

            foreach (var e in frame)
                handler(e);
        }
    }
}
