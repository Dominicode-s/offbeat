using System;
using System.Collections.Generic;

namespace Offbeat.Core.Input
{
    /// <summary>
    /// Removes the auto-repeat key-downs Windows sends while a key is held, so a held key is one press.
    /// Also tracks when each held key last produced an event, which tells real holds (still repeating)
    /// apart from keys whose release was lost.
    /// </summary>
    /// <remarks>
    /// Feed it every event, including ones that will be discarded for other reasons (e.g. while
    /// Offbeat is in the background), so it knows which keys are already held.
    /// </remarks>
    public sealed class KeyRepeatFilter
    {
        /// <summary>
        /// How long a held key can go without any event (press or auto-repeat) before it may be considered
        /// released. Windows' longest repeat delay (1 s) plus its slowest repeat period (~400 ms), with margin.
        /// </summary>
        public const long QUIET_NANOS = 1_500_000_000;

        /// <summary>Fallback for keys with no virtual key, whose physical state can't be read.</summary>
        public const long UNCHECKABLE_QUIET_NANOS = 30_000_000_000;

        // Identity → (virtual key, time of last event) for every held key.
        private readonly Dictionary<(nint Device, int Key), (ushort Vk, long LastSeen)> held = new Dictionary<(nint, int), (ushort, long)>();
        private readonly List<(nint, int)> stale = new List<(nint, int)>();

        /// <returns>False if <paramref name="e"/> is an auto-repeat of a key that is already down.</returns>
        public bool ShouldPass(in TimedInputEvent e)
        {
            if (!e.IsKey)
                return true;

            var identity = e.Identity;

            if (e.Kind == InputKind.KeyDown)
            {
                bool isNew = !held.ContainsKey(identity);
                held[identity] = (e.VirtualKey, e.Time);
                return isNew;
            }

            held.Remove(identity);
            return true;
        }

        /// <summary>Whether this filter currently considers the key held.</summary>
        public bool IsHeld((nint Device, int Key) identity) => held.ContainsKey(identity);

        /// <summary>
        /// Forgets keys whose release was lost (e.g. released on the lock screen), so the next real press isn't
        /// mistaken for an auto-repeat. A key counts as lost only if it has been quiet for <see cref="QUIET_NANOS"/>
        /// and <paramref name="isPhysicallyDown"/> says it's up. A held key normally keeps auto-repeating, which
        /// guards against keys whose physical state can't be read reliably (e.g. the numpad with NumLock on). That
        /// guard fails if another key was pressed since, because Windows only repeats the last key: such a key held
        /// over <see cref="QUIET_NANOS"/> can get an early synthetic release. Keys with no virtual key can't be checked
        /// at all and are forgotten after <see cref="UNCHECKABLE_QUIET_NANOS"/>.
        /// </summary>
        /// <returns>How many keys were forgotten.</returns>
        public int ForgetReleased(Func<ushort, bool> isPhysicallyDown, long now)
        {
            ArgumentNullException.ThrowIfNull(isPhysicallyDown);
            stale.Clear();

            foreach (var (identity, (vk, lastSeen)) in held)
            {
                if (isLost(vk, lastSeen, isPhysicallyDown, now))
                    stale.Add(identity);
            }

            foreach (var identity in stale)
                held.Remove(identity);

            return stale.Count;
        }

        /// <summary>Forgets all held keys.</summary>
        public void Reset() => held.Clear();

        private static bool isLost(ushort vk, long lastSeen, Func<ushort, bool> isPhysicallyDown, long now) =>
            vk == 0
                ? now - lastSeen >= UNCHECKABLE_QUIET_NANOS
                : now - lastSeen >= QUIET_NANOS && !isPhysicallyDown(vk);
    }
}
