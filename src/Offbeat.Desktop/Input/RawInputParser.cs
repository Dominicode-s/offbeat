using System;
using System.Buffers.Binary;
using Offbeat.Core.Input;

namespace Offbeat.Desktop.Input
{
    /// <summary>
    /// Turns a RAWINPUT structure (as returned by GetRawInputData, 64-bit layout) into events.
    /// Pure: no OS calls, so it can be tested with hand-built buffers.
    /// </summary>
    internal static class RawInputParser
    {
        // RAWINPUTHEADER: DWORD dwType, DWORD dwSize, HANDLE hDevice, WPARAM wParam.
        public const int HEADER_SIZE = 24;
        private const int header_device_offset = 8;

        // RAWKEYBOARD: USHORT MakeCode, Flags, Reserved, VKey; UINT Message, ExtraInformation.
        private const int keyboard_size = 16;
        private const ushort ri_key_break = 0x01;
        private const ushort ri_key_e0 = 0x02;
        private const ushort ri_key_e1 = 0x04;
        private const ushort keyboard_overrun_make_code = 0xFF;
        private const ushort vk_fake = 0xFF;

        // RAWMOUSE: USHORT usFlags; (2 bytes padding) union { ULONG ulButtons; struct { USHORT usButtonFlags, usButtonData; } }; ...
        private const int mouse_button_flags_offset = 4;
        private const int mouse_min_size = 8;

        /// <summary>The most events one RAWINPUT can produce (five buttons, each down and up).</summary>
        public const int MAX_EVENTS = 10;

        private static readonly (ushort Down, ushort Up, MouseButton Button)[] mouse_buttons =
        {
            (0x0001, 0x0002, MouseButton.Left),
            (0x0004, 0x0008, MouseButton.Right),
            (0x0010, 0x0020, MouseButton.Middle),
            (0x0040, 0x0080, MouseButton.X1),
            (0x0100, 0x0200, MouseButton.X2),
        };

        /// <summary>
        /// Parses one RAWINPUT. Mouse movement and wheel data are ignored; only button transitions produce events.
        /// </summary>
        /// <returns>The number of events written to <paramref name="output"/> (0 if the input isn't a usable key or button).</returns>
        public static int Parse(ReadOnlySpan<byte> rawInput, long time, Span<TimedInputEvent> output)
        {
            if (rawInput.Length < HEADER_SIZE)
                return 0;

            uint type = BinaryPrimitives.ReadUInt32LittleEndian(rawInput);
            nint device = (nint)BinaryPrimitives.ReadInt64LittleEndian(rawInput[header_device_offset..]);
            var data = rawInput[HEADER_SIZE..];

            switch (type)
            {
                case Native.RIM_TYPEKEYBOARD:
                    return parseKeyboard(data, device, time, output);

                case Native.RIM_TYPEMOUSE:
                    return parseMouse(data, device, time, output);

                default:
                    return 0;
            }
        }

        private static int parseKeyboard(ReadOnlySpan<byte> data, nint device, long time, Span<TimedInputEvent> output)
        {
            if (data.Length < keyboard_size || output.IsEmpty)
                return 0;

            ushort makeCode = BinaryPrimitives.ReadUInt16LittleEndian(data);
            ushort flags = BinaryPrimitives.ReadUInt16LittleEndian(data[2..]);
            ushort vKey = BinaryPrimitives.ReadUInt16LittleEndian(data[6..]);

            // 0xFF virtual keys are halves of escaped sequences (e.g. Pause, or fake shifts around
            // NumLock-affected keys); overrun means the keyboard's buffer overflowed.
            if (vKey == vk_fake || makeCode == keyboard_overrun_make_code)
                return 0;

            ushort scanCode = makeCode;
            if ((flags & ri_key_e0) != 0)
                scanCode |= 0xE000;
            else if ((flags & ri_key_e1) != 0)
                scanCode |= 0xE100;

            var kind = (flags & ri_key_break) != 0 ? InputKind.KeyUp : InputKind.KeyDown;
            output[0] = new TimedInputEvent(time, device, kind, vKey, scanCode);
            return 1;
        }

        private static int parseMouse(ReadOnlySpan<byte> data, nint device, long time, Span<TimedInputEvent> output)
        {
            if (data.Length < mouse_min_size)
                return 0;

            ushort buttonFlags = BinaryPrimitives.ReadUInt16LittleEndian(data[mouse_button_flags_offset..]);
            if (buttonFlags == 0)
                return 0;

            int count = 0;

            // One report can carry several transitions. Downs come before ups for the same button,
            // so a press and release within one report still reads as a tap.
            foreach (var (down, up, button) in mouse_buttons)
            {
                if ((buttonFlags & down) != 0 && count < output.Length)
                    output[count++] = new TimedInputEvent(time, device, InputKind.ButtonDown, (ushort)button, 0);
                if ((buttonFlags & up) != 0 && count < output.Length)
                    output[count++] = new TimedInputEvent(time, device, InputKind.ButtonUp, (ushort)button, 0);
            }

            return count;
        }
    }
}
