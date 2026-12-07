using System;
using System.Collections.Generic;

namespace Offbeat.Core.Input
{
    /// <summary>
    /// Removes the auto-repeat key-downs Windows sends while a key is held, so a held key is one press.
    /// </summary>
    /// <remarks>
    /// Feed it every event, including ones that will be discarded for other reasons (e.g. while
    /// Offbeat is in the background), so it knows which keys are already held.
    /// </remarks>
    public sealed class KeyRepeatFilter
    {
        // Identity → virtual key, for reconciling with the physical key state.
        private readonly Dictionary<(nint Device, int Key), ushort> held = new Dictionary<(nint, int), ushort>();
        private readonly List<(nint, int)> stale = new List<(nint, int)>();

        /// <returns>False if <paramref name="e"/> is an auto-repeat of a key that is already down.</returns>
        public bool ShouldPass(in TimedInputEvent e)
        {
            if (!e.IsKey)
                return true;

            if (e.Kind == InputKind.KeyDown)
                return held.TryAdd(e.Identity, e.VirtualKey);

            held.Remove(e.Identity);
            return true;
        }

        /// <summary>
        /// Forgets keys whose release was lost: they're held according to this filter but
        /// <paramref name="isPhysicallyDown"/> says their virtual key is up. Otherwise the next real press of such
        /// a key would be mistaken for an auto-repeat.
        /// </summary>
        /// <returns>How many keys were forgotten.</returns>
        public int ForgetReleased(Func<ushort, bool> isPhysicallyDown)
        {
            ArgumentNullException.ThrowIfNull(isPhysicallyDown);
            stale.Clear();

            foreach (var (identity, vk) in held)
            {
                if (!isPhysicallyDown(vk))
                    stale.Add(identity);
            }

            foreach (var identity in stale)
                held.Remove(identity);

            return stale.Count;
        }

        /// <summary>Forgets all held keys.</summary>
        public void Reset() => held.Clear();
    }
}
