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

    /// <summary>
    /// One key or button press or release, timestamped when the OS delivered it.
    /// </summary>
    /// <param name="Time">When the event was received, in <see cref="Timing.Clock.Now"/> nanoseconds.</param>
    /// <param name="Device">Identifies the physical device (a Raw Input handle on Windows); 0 for injected input.</param>
    /// <param name="Kind">What happened.</param>
    /// <param name="Code">Windows virtual-key code for keys, or a <see cref="MouseButton"/> for buttons.</param>
    /// <param name="ScanCode">Keyboard make code, with 0xE000 added for E0-prefixed keys (e.g. right Ctrl is 0xE01D) and 0xE100 for E1. 0 for buttons.</param>
    public readonly record struct TimedInputEvent(long Time, nint Device, InputKind Kind, ushort Code, ushort ScanCode)
    {
        public bool IsPress => Kind is InputKind.KeyDown or InputKind.ButtonDown;

        public bool IsKey => Kind is InputKind.KeyDown or InputKind.KeyUp;
    }

    /// <summary>Health counters for an input source, for the debug screen.</summary>
    /// <param name="Received">Every OS input message read, including mouse movement (which produces no events).</param>
    /// <param name="Queued">Events handed to the consumer.</param>
    /// <param name="Dropped">Events lost because the consumer didn't drain fast enough.</param>
    /// <param name="Repeats">Key auto-repeats filtered out.</param>
    /// <param name="Background">Events ignored because Offbeat wasn't the foreground app.</param>
    /// <param name="RegistrationsRestored">Times something else in the process took over the input registration and it was taken back.</param>
    public readonly record struct TimedInputStats(long Received, long Queued, long Dropped, long Repeats, long Background, long RegistrationsRestored);
}
