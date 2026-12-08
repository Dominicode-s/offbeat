using System.Collections.Generic;
using System.Linq;
using Offbeat.Core.Drills;
using Offbeat.Core.Input;

namespace Offbeat.Game.Drills
{
    /// <summary>
    /// Which keys tap in a drill, as in osu!: two keyboard keys (Z and X unless the profile says otherwise) and the left
    /// and right mouse buttons. Anything else is ignored.
    /// </summary>
    public sealed class DrillKeys
    {
        public const ushort VK_LBUTTON = 0x01;
        public const ushort VK_RBUTTON = 0x02;
        public const ushort VK_Z = 0x5A;
        public const ushort VK_X = 0x58;

        public static readonly DrillKeys DEFAULT = new DrillKeys(VK_Z, VK_X);

        public DrillKeys(ushort primary, ushort secondary)
        {
            Primary = primary;
            Secondary = secondary;
        }

        /// <summary>From a profile's preferred keys: the first two, or Z and X if it has fewer.</summary>
        public static DrillKeys From(IReadOnlyList<ushort> preferred) =>
            preferred.Count >= 2 && preferred[0] != preferred[1] ? new DrillKeys(preferred[0], preferred[1]) : DEFAULT;

        public ushort Primary { get; }

        public ushort Secondary { get; }

        /// <summary>The tap a press is, or null if it isn't one of the drill keys.</summary>
        public TapKey? Map(TimedInputEvent e)
        {
            if (!e.IsPress)
                return null;

            ushort vk = e.VirtualKey;

            if (vk == Primary || vk == VK_LBUTTON)
                return TapKey.Primary;
            if (vk == Secondary || vk == VK_RBUTTON)
                return TapKey.Secondary;

            return null;
        }

        /// <summary>"Z X", for showing the player.</summary>
        public string Describe() => $"{PrimaryName} {SecondaryName}";

        /// <summary>The first key's name, e.g. "Z".</summary>
        public string PrimaryName => name(Primary);

        /// <summary>The second key's name, e.g. "X".</summary>
        public string SecondaryName => name(Secondary);

        private static string name(ushort vk) => vk switch
        {
            >= 0x30 and <= 0x39 or >= 0x41 and <= 0x5A => ((char)vk).ToString(),
            0x20 => "Space",
            _ => $"key {vk:X2}",
        };
    }
}
