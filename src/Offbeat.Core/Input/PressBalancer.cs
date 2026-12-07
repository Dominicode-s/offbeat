using System;
using System.Collections.Generic;

namespace Offbeat.Core.Input
{
    /// <summary>
    /// Keeps the event stream balanced: every press the consumer sees gets exactly one release, and no
    /// release arrives without its press.
    /// </summary>
    /// <remarks>
    /// Presses only pass while Offbeat is in the foreground. A release passes whenever its press was passed,
    /// even if focus has since moved elsewhere (otherwise Alt+Tab mid-press leaves the key stuck down for the
    /// consumer). Releases without a passed press (e.g. the click that brought Offbeat to the front) are dropped.
    /// This only ever reveals release timing for keys pressed inside Offbeat.
    /// </remarks>
    public sealed class PressBalancer
    {
        // Identity → virtual key of every press passed to the consumer and not yet released.
        private readonly Dictionary<(nint Device, int Key), (ushort Vk, TimedInputEvent Press)> down = new Dictionary<(nint, int), (ushort, TimedInputEvent)>();
        private readonly List<(nint, int)> stale = new List<(nint, int)>();

        /// <summary>Number of presses currently awaiting their release.</summary>
        public int Held => down.Count;

        /// <returns>Whether to pass <paramref name="e"/> to the consumer.</returns>
        public bool ShouldPass(in TimedInputEvent e, bool foreground)
        {
            if (e.IsPress)
            {
                if (!foreground)
                    return false;

                down[e.Identity] = (e.VirtualKey, e);
                return true;
            }

            return down.Remove(e.Identity);
        }

        /// <summary>
        /// Ends presses whose release was lost (the consumer saw the press, but <paramref name="isPhysicallyDown"/>
        /// says the key is now up), appending a <see cref="TimedInputCaveats.SyntheticRelease"/> for each to
        /// <paramref name="releases"/>.
        /// </summary>
        /// <returns>How many releases were added.</returns>
        public int ReleaseLost(Func<ushort, bool> isPhysicallyDown, long now, List<TimedInputEvent> releases)
        {
            ArgumentNullException.ThrowIfNull(isPhysicallyDown);
            ArgumentNullException.ThrowIfNull(releases);
            stale.Clear();

            foreach (var (identity, (vk, press)) in down)
            {
                if (isPhysicallyDown(vk))
                    continue;

                stale.Add(identity);
                var kind = press.IsKey ? InputKind.KeyUp : InputKind.ButtonUp;
                releases.Add(press with { Time = now, Kind = kind, Caveats = TimedInputCaveats.SyntheticRelease });
            }

            foreach (var identity in stale)
                down.Remove(identity);

            return stale.Count;
        }
    }
}
