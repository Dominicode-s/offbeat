using Offbeat.Core.Input;

namespace Offbeat.Game.Input
{
    /// <summary>Names for keys and buttons, for showing the player.</summary>
    public static class KeyNames
    {
        /// <summary>A key's name, telling left from right where the scan code does (they share a virtual-key code).</summary>
        public static string Of(ushort code, ushort scanCode, bool button) => button ? Of(code, true) : scanCode switch
        {
            0x36 => "Right Shift",
            0xE01D => "Right Ctrl",
            0xE038 => "Right Alt",
            0xE01C => "Num Enter",
            _ => Of(code),
        };

        public static string Of(ushort code, bool button) => button
            ? (MouseButton)code switch
            {
                MouseButton.Left => "Left button / pen tip",
                MouseButton.Right => "Right button",
                MouseButton.Middle => "Middle button",
                MouseButton.X1 => "Back button",
                MouseButton.X2 => "Forward button",
                _ => "Button",
            }
            : Of(code);

        public static string Of(ushort vk) => vk switch
        {
            >= 0x30 and <= 0x39 or >= 0x41 and <= 0x5A => ((char)vk).ToString(),
            >= 0x60 and <= 0x69 => "Num " + (char)('0' + vk - 0x60),
            >= 0x70 and <= 0x87 => "F" + (vk - 0x6F).ToString(System.Globalization.CultureInfo.InvariantCulture),
            0x08 => "Backspace",
            0x09 => "Tab",
            0x0D => "Enter",
            0x10 or 0xA0 => "Shift",
            0xA1 => "Right Shift",
            0x11 or 0xA2 => "Ctrl",
            0xA3 => "Right Ctrl",
            0x12 or 0xA4 => "Alt",
            0xA5 => "Right Alt",
            0x5B or 0x5C => "Win",
            0x14 => "Caps Lock",
            0x1B => "Esc",
            0x20 => "Space",
            0x25 => "Left",
            0x26 => "Up",
            0x27 => "Right",
            0x28 => "Down",
            0xBA => ";",
            0xBB => "=",
            0xBC => ",",
            0xBD => "-",
            0xBE => ".",
            0xBF => "/",
            0xC0 => "`",
            0xDB => "[",
            0xDC => "\\",
            0xDD => "]",
            0xDE => "'",
            _ => $"key {vk:X2}",
        };
    }
}
