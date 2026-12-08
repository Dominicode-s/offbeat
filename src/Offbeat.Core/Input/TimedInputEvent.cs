using System;

namespace Offbeat.Core.Input
{
    public enum InputKind : byte
    {
        KeyDown = 1,
        KeyUp,
        ButtonDown,
        ButtonUp,
    }

    /// <summary>A mouse button, or a tablet pen tip reported as one.</summary>
    public enum MouseButton : ushort
    {
        Left = 1,
        Right,
        Middle,
        X1,
        X2,
    }

    [Flags]
    public enum TimedInputCaveats : byte
    {
        None = 0,

        /// <summary>
        /// A garbage collection paused the process while the input thread was waiting for this event, so its
        /// timestamp may be late by up to the pause length (typically well under 2 ms). The event may also have
        /// arrived after the pause, in which case the timestamp is exact; there's no way to tell which.
        /// </summary>
        GcDuringWait = 1 << 0,

        /// <summary>
        /// A release Offbeat inserted because the real one never arrived (e.g. the key was released on the lock
        /// screen). <see cref="TimedInputEvent.Time"/> is when the loss was detected, not when the key went up.
        /// </summary>
        SyntheticRelease = 1 << 1,
    }

    /// <summary>
    /// One key or button press or release, timestamped when the OS delivered it.
    /// </summary>
    /// <param name="Time">When the event was received, in <see cref="Timing.Clock.Now"/> nanoseconds.</param>
    /// <param name="Device">Identifies the physical device (a Raw Input handle on Windows); 0 for injected input.</param>
    /// <param name="Kind">What happened.</param>
    /// <param name="Code">Windows virtual-key code for keys, or a <see cref="MouseButton"/> for buttons.</param>
    /// <param name="ScanCode">Keyboard make code, with 0xE000 added for E0-prefixed keys (e.g. right Ctrl is 0xE01D) and 0xE100 for E1. 0 for buttons.</param>
    /// <param name="Caveats">Caveats about this event's timing.</param>
    public readonly record struct TimedInputEvent(long Time, nint Device, InputKind Kind, ushort Code, ushort ScanCode, TimedInputCaveats Caveats = TimedInputCaveats.None)
    {
        public bool IsPress => Kind is InputKind.KeyDown or InputKind.ButtonDown;

        public bool IsKey => Kind is InputKind.KeyDown or InputKind.KeyUp;

        /// <summary>Identifies the physical key or button on its device: same value for its press and release.</summary>
        public (nint Device, int Key) Identity =>
            (Device, IsKey ? (ScanCode != 0 ? ScanCode : 0x10000 | Code) : 0x20000 | Code);

        /// <summary>
        /// The Windows virtual-key code for checking this key or button's physical state
        /// (e.g. with GetAsyncKeyState). For buttons, the VK_*BUTTON code.
        /// </summary>
        public ushort VirtualKey => IsKey ? Code : (ushort)((MouseButton)Code switch
        {
            MouseButton.Left => 0x01,
            MouseButton.Right => 0x02,
            MouseButton.Middle => 0x04,
            MouseButton.X1 => 0x05,
            MouseButton.X2 => 0x06,
            _ => 0,
        });
    }

    /// <summary>Health counters for an input source, for the debug screen.</summary>
    /// <param name="Received">Every OS input message read, including mouse movement (which produces no events).</param>
    /// <param name="Queued">Events handed to the consumer.</param>
    /// <param name="Dropped">Events lost because the consumer didn't drain fast enough.</param>
    /// <param name="Repeats">Key auto-repeats filtered out.</param>
    /// <param name="Background">Presses ignored because Offbeat wasn't the foreground app.</param>
    /// <param name="RegistrationsRestored">Times something else in the process took over the input registration and it was taken back.</param>
    /// <param name="GcDuringWait">Events flagged <see cref="TimedInputCaveats.GcDuringWait"/>.</param>
    /// <param name="SyntheticReleases">Releases inserted because the real one was lost.</param>
    /// <param name="Errors">Unexpected errors in the input source (only the first is logged).</param>
    public readonly record struct TimedInputStats(
        long Received,
        long Queued,
        long Dropped,
        long Repeats,
        long Background,
        long RegistrationsRestored,
        long GcDuringWait,
        long SyntheticReleases,
        long Errors);
}
