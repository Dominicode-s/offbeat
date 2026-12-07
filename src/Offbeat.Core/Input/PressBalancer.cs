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
        // Identity → the press passed to the consumer and not yet released, and whether the last check found it up.
        private readonly Dictionary<(nint Device, int Key), (TimedInputEvent Press, bool SuspectedUp)> down = new Dictionary<(nint, int), (TimedInputEvent, bool)>();
        private readonly List<(nint, int)> stale = new List<(nint, int)>();
        private readonly List<(nint, int)> suspect = new List<(nint, int)>();

        /// <summary>Number of presses currently awaiting their release.</summary>
        public int Held => down.Count;

        /// <returns>Whether to pass <paramref name="e"/> to the consumer.</returns>
        public bool ShouldPass(in TimedInputEvent e, bool foreground)
        {
            if (e.IsPress)
            {
                if (!foreground)
                    return false;

                down[e.Identity] = (e, false);
                return true;
            }

            return down.Remove(e.Identity);
        }

        /// <summary>
        /// Ends presses whose release was lost, appending a <see cref="TimedInputCaveats.SyntheticRelease"/> for each
        /// to <paramref name="releases"/>.
        /// </summary>
        /// <param name="isKeyHeld">For keys: whether the key is still held. Pass <see cref="KeyRepeatFilter.IsHeld"/> after calling <see cref="KeyRepeatFilter.ForgetReleased"/>, so both agree.</param>
        /// <param name="isPhysicallyDown">For mouse buttons: the physical button state by virtual key.</param>
        /// <param name="now">Timestamp for the synthetic releases.</param>
        /// <param name="releases">Receives the synthetic releases.</param>
        /// <remarks>
        /// Buttons don't auto-repeat, so a button must read up on two consecutive checks before its release counts
        /// as lost; a real release still in flight during the first check arrives before the second.
        /// </remarks>
        /// <returns>How many releases were added.</returns>
        public int ReleaseLost(Func<(nint Device, int Key), bool> isKeyHeld, Func<ushort, bool> isPhysicallyDown, long now, List<TimedInputEvent> releases)
        {
            ArgumentNullException.ThrowIfNull(isKeyHeld);
            ArgumentNullException.ThrowIfNull(isPhysicallyDown);
            ArgumentNullException.ThrowIfNull(releases);
            stale.Clear();
            suspect.Clear();

            foreach (var (identity, (press, suspectedUp)) in down)
            {
                bool held = press.IsKey ? isKeyHeld(identity) : isPhysicallyDown(press.VirtualKey);

                if (held)
                {
                    if (suspectedUp)
                        suspect.Add(identity); // clear the suspicion below
                    continue;
                }

                if (press.IsKey || suspectedUp)
                {
                    stale.Add(identity);
                    var kind = press.IsKey ? InputKind.KeyUp : InputKind.ButtonUp;
                    releases.Add(press with { Time = now, Kind = kind, Caveats = TimedInputCaveats.SyntheticRelease });
                }
                else
                {
                    suspect.Add(identity);
                }
            }

            foreach (var identity in stale)
                down.Remove(identity);

            // Toggle suspicion: newly suspected buttons become suspected; held ones that were suspected are cleared.
            foreach (var identity in suspect)
            {
                var (press, suspectedUp) = down[identity];
                down[identity] = (press, !suspectedUp);
            }

            return stale.Count;
        }
    }
}
