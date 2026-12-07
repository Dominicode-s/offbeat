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
        private readonly HashSet<(nint Device, int Key)> held = new HashSet<(nint, int)>();

        /// <returns>False if <paramref name="e"/> is an auto-repeat of a key that is already down.</returns>
        public bool ShouldPass(in TimedInputEvent e)
        {
            if (!e.IsKey)
                return true;

            // Scan codes identify physical keys; fall back to the virtual key if a device reports none.
            var key = (e.Device, e.ScanCode != 0 ? e.ScanCode : 0x10000 | e.Code);

            if (e.Kind == InputKind.KeyDown)
                return held.Add(key);

            held.Remove(key);
            return true;
        }

        /// <summary>Forgets held keys, e.g. after input was interrupted and releases may have been missed.</summary>
        public void Reset() => held.Clear();
    }
}
