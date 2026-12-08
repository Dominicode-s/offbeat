using System;
using System.Collections.Generic;
using System.Linq;
using Offbeat.Core.Input;
using Offbeat.Core.Scoring;

namespace Offbeat.Core.Hardware
{
    /// <summary>One input's taps in a <see cref="DeviceComparison"/>.</summary>
    /// <param name="Device">The device.</param>
    /// <param name="IsButton">Mouse buttons or pen taps, rather than keys.</param>
    /// <param name="Stats">Its counted taps against the beat.</param>
    /// <param name="Order">When it was first used (0 first): the first is the reference the others are compared with.</param>
    public sealed record DeviceTaps(nint Device, bool IsButton, HitErrorStats Stats, int Order);

    /// <summary>
    /// Taps along to one beat with several inputs (a keyboard, a mouse, a tablet pen) kept apart, so their latencies can be
    /// compared: the player taps the same way with each, so a difference between their mean errors is the inputs'.
    /// </summary>
    public sealed class DeviceComparison
    {
        /// <summary>Taps discarded when an input is first used (while the player settles in with it).</summary>
        public const int WARM_UP_TAPS = 4;

        /// <summary>Taps an input needs before its figure's shown.</summary>
        public const int MIN_TAPS = 20;

        private readonly Dictionary<(nint, bool), (TapSession Session, int Order)> inputs = new Dictionary<(nint, bool), (TapSession, int)>();

        /// <summary>Adds a press matched to its nearest beat. Releases are ignored.</summary>
        public void Add(TimedInputEvent e, long beat, long beatTime, double beatIntervalNanos)
        {
            if (!e.IsPress)
                return;

            var key = (e.Device, !e.IsKey);
            if (!inputs.TryGetValue(key, out var input))
                inputs[key] = input = (new TapSession(WARM_UP_TAPS), inputs.Count);

            input.Session.Add(e.Time, beat, beatTime, beatIntervalNanos);
        }

        /// <summary>Every input used, in the order first used.</summary>
        public IReadOnlyList<DeviceTaps> Inputs => inputs.Select(i => new DeviceTaps(i.Key.Item1, i.Key.Item2, i.Value.Session.Stats, i.Value.Order))
                                                         .OrderBy(i => i.Order).ToList();

        /// <summary>
        /// How much later than the first input (with enough taps) another one is, in nanoseconds: positive means slower.
        /// Null until both have <see cref="MIN_TAPS"/>.
        /// </summary>
        public double? LatencyVersusFirst(DeviceTaps input)
        {
            ArgumentNullException.ThrowIfNull(input);
            var reference = Inputs.FirstOrDefault(i => i.Stats.Count >= MIN_TAPS);
            if (reference == null || input.Stats.Count < MIN_TAPS || reference == input)
                return null;
            return input.Stats.MeanNanos - reference.Stats.MeanNanos;
        }

        public void Reset() => inputs.Clear();
    }
}
