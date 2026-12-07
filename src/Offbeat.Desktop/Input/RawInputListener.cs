using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading;
using Offbeat.Core.Input;
using Offbeat.Core.Timing;

namespace Offbeat.Desktop.Input
{
    public sealed record RawInputOptions
    {
        public bool Keyboard { get; init; } = true;

        public bool Mouse { get; init; } = true;

        /// <summary>
        /// Drop events while another app is in the foreground, so nothing typed into osu! or anywhere
        /// else is ever recorded. Only tests should turn this off.
        /// </summary>
        public bool ForegroundOnly { get; init; } = true;

        public int BufferSize { get; init; } = 4096;

        /// <summary>Receives diagnostic messages (called from the listener thread).</summary>
        public Action<string>? Log { get; init; }
    }

    /// <summary>
    /// Captures keyboard and mouse button events through Windows Raw Input on a dedicated thread,
    /// stamping each with <see cref="Clock.Now"/> as soon as it's read from the message queue.
    /// </summary>
    /// <remarks>
    /// Raw Input registration is per process and per device type: whoever registers last receives the
    /// input. SDL (used by osu-framework) must therefore not register its own keyboard or mouse raw input:
    /// see <c>Program.Main</c>. As a safety net, a watchdog checks the registration every
    /// <see cref="watchdog_interval_ms"/> and takes it back if something else has claimed it, counting
    /// each occurrence in <see cref="TimedInputStats.RegistrationsRestored"/>.
    /// </remarks>
    [SupportedOSPlatform("windows")]
    public sealed class RawInputListener : ITimedInputSource, IDisposable
    {
        private const uint wm_stop = Native.WM_APP + 1;
        private const nuint watchdog_timer_id = 1;
        private const uint watchdog_interval_ms = 500;

        private static int classCounter;

        private readonly RawInputOptions options;
        private readonly SpscRing<TimedInputEvent> ring;
        private readonly KeyRepeatFilter repeatFilter = new KeyRepeatFilter();
        private readonly Thread thread;
        private readonly ManualResetEventSlim started = new ManualResetEventSlim();
        private readonly uint processId = (uint)Environment.ProcessId;

        private Exception? startupError;
        private nint hwnd;

        // Written only by the listener thread; read from anywhere through Stats.
        private long received, queued, repeats, background, restored;

        private RawInputListener(RawInputOptions options)
        {
            this.options = options;
            ring = new SpscRing<TimedInputEvent>(options.BufferSize);
            thread = new Thread(run)
            {
                Name = "Offbeat raw input",
                IsBackground = true,
                // The thread sleeps in GetMessage almost all the time; when input arrives it should
                // run before anything else so the timestamp is taken promptly.
                Priority = ThreadPriority.Highest,
            };
        }

        /// <summary>Starts listening. Throws if the window or the Raw Input registration can't be created.</summary>
        public static RawInputListener Start(RawInputOptions? options = null)
        {
            var listener = new RawInputListener(options ?? new RawInputOptions());
            listener.thread.Start();
            listener.started.Wait();

            if (listener.startupError != null)
                throw new InvalidOperationException("Raw input listener failed to start.", listener.startupError);

            return listener;
        }

        public void Drain(List<TimedInputEvent> into) => ring.DrainTo(into);

        public TimedInputStats Stats => new TimedInputStats(
            Interlocked.Read(ref received),
            Interlocked.Read(ref queued),
            ring.Dropped,
            Interlocked.Read(ref repeats),
            Interlocked.Read(ref background),
            Interlocked.Read(ref restored));

        public void Dispose()
        {
            if (hwnd != 0 && thread.IsAlive)
                Native.PostMessageW(hwnd, wm_stop, 0, 0);

            thread.Join(TimeSpan.FromSeconds(2));
            started.Dispose();
        }

        private void run()
        {
            string className = $"OffbeatRawInput{Interlocked.Increment(ref classCounter)}";
            nint instance = Native.GetModuleHandleW(null);
            nint classNamePtr = Marshal.StringToHGlobalUni(className);
            bool classRegistered = false;

            try
            {
                try
                {
                    var wc = new Native.WNDCLASSEXW
                    {
                        Size = (uint)Marshal.SizeOf<Native.WNDCLASSEXW>(),
                        WndProc = Native.DefWindowProcAddress,
                        Instance = instance,
                        ClassName = classNamePtr,
                    };

                    if (Native.RegisterClassExW(wc) == 0)
                        throw Native.LastError("RegisterClassEx");

                    classRegistered = true;

                    hwnd = Native.CreateWindowExW(0, className, null, 0, 0, 0, 0, 0, Native.HWND_MESSAGE, 0, instance, 0);
                    if (hwnd == 0)
                        throw Native.LastError("CreateWindowEx");

                    register();

                    if (Native.SetTimer(hwnd, watchdog_timer_id, watchdog_interval_ms, 0) == 0)
                        throw Native.LastError("SetTimer");
                }
                catch (Exception e)
                {
                    startupError = e;
                    return;
                }
                finally
                {
                    started.Set();
                }

                messageLoop();
            }
            finally
            {
                if (hwnd != 0)
                {
                    unregister();
                    Native.KillTimer(hwnd, watchdog_timer_id);
                    Native.DestroyWindow(hwnd);
                }

                if (classRegistered)
                    Native.UnregisterClassW(className, instance);

                Marshal.FreeHGlobal(classNamePtr);
            }
        }

        private unsafe void messageLoop()
        {
            // 64 bytes covers RAWINPUT for keyboard (40) and mouse (48) on 64-bit Windows.
            byte* buffer = stackalloc byte[64];
            Span<TimedInputEvent> parsed = stackalloc TimedInputEvent[RawInputParser.MAX_EVENTS];

            while (true)
            {
                int result = Native.GetMessageW(out var msg, 0, 0, 0);
                // Stamp first, before any other work.
                long now = Clock.Now;

                if (result <= 0)
                    return; // WM_QUIT or error

                switch (msg.Message)
                {
                    case Native.WM_INPUT:
                        handleInput(msg.LParam, now, buffer, parsed);
                        break;

                    case Native.WM_TIMER when msg.WParam == (nint)watchdog_timer_id:
                        checkRegistration();
                        continue; // timer messages need no default handling

                    case wm_stop:
                        return;
                }

                // For WM_INPUT, DefWindowProc lets the system clean up the raw input data.
                Native.DispatchMessageW(msg);
            }
        }

        private unsafe void handleInput(nint rawInput, long now, byte* buffer, Span<TimedInputEvent> parsed)
        {
            Interlocked.Increment(ref received);

            uint size = 64;
            uint copied = Native.GetRawInputData(rawInput, Native.RID_INPUT, buffer, ref size, RawInputParser.HEADER_SIZE);
            if (copied == uint.MaxValue)
                return;

            int count = RawInputParser.Parse(new ReadOnlySpan<byte>(buffer, (int)copied), now, parsed);
            if (count == 0)
                return;

            bool foreground = !options.ForegroundOnly || isForeground();

            for (int i = 0; i < count; i++)
            {
                // The repeat filter sees every event so it knows which keys are held, even in the background.
                if (!repeatFilter.ShouldPass(parsed[i]))
                {
                    Interlocked.Increment(ref repeats);
                    continue;
                }

                if (!foreground)
                {
                    Interlocked.Increment(ref background);
                    continue;
                }

                if (ring.TryPush(parsed[i]))
                    Interlocked.Increment(ref queued);
            }
        }

        private bool isForeground()
        {
            nint foreground = Native.GetForegroundWindow();
            if (foreground == 0)
                return false;

            Native.GetWindowThreadProcessId(foreground, out uint pid);
            return pid == processId;
        }

        private Native.RAWINPUTDEVICE[] devices(uint flags, nint target)
        {
            var list = new List<Native.RAWINPUTDEVICE>(2);

            if (options.Keyboard)
                list.Add(new Native.RAWINPUTDEVICE { UsagePage = Native.HID_USAGE_PAGE_GENERIC, Usage = Native.HID_USAGE_GENERIC_KEYBOARD, Flags = flags, Target = target });
            if (options.Mouse)
                list.Add(new Native.RAWINPUTDEVICE { UsagePage = Native.HID_USAGE_PAGE_GENERIC, Usage = Native.HID_USAGE_GENERIC_MOUSE, Flags = flags, Target = target });

            return list.ToArray();
        }

        private void register()
        {
            // INPUTSINK: receive input even though this message-only window is never the foreground
            // window. Whether Offbeat itself is in the foreground is checked per event instead.
            var list = devices(Native.RIDEV_INPUTSINK, hwnd);
            if (list.Length > 0 && !Native.RegisterRawInputDevices(list, (uint)list.Length, (uint)Marshal.SizeOf<Native.RAWINPUTDEVICE>()))
                throw Native.LastError("RegisterRawInputDevices");
        }

        private void unregister()
        {
            // Only remove registrations that are still ours, so we never tear down someone else's.
            var current = registered();
            var mine = Array.FindAll(devices(Native.RIDEV_REMOVE, 0), d => current.Exists(c => c.UsagePage == d.UsagePage && c.Usage == d.Usage && c.Target == hwnd));
            if (mine.Length > 0)
                Native.RegisterRawInputDevices(mine, (uint)mine.Length, (uint)Marshal.SizeOf<Native.RAWINPUTDEVICE>());
        }

        private void checkRegistration()
        {
            var current = registered();

            foreach (var wanted in devices(0, hwnd))
            {
                if (current.Exists(c => c.UsagePage == wanted.UsagePage && c.Usage == wanted.Usage && c.Target == hwnd))
                    continue;

                try
                {
                    register();
                    Interlocked.Increment(ref restored);
                    // Releases may have been missed while another target held the registration.
                    repeatFilter.Reset();
                    options.Log?.Invoke($"Raw input registration for usage {wanted.UsagePage:X}/{wanted.Usage:X} was taken by another window and has been restored.");
                }
                catch (InvalidOperationException)
                {
                    // Try again on the next tick.
                }

                return;
            }
        }

        private static List<Native.RAWINPUTDEVICE> registered()
        {
            uint size = (uint)Marshal.SizeOf<Native.RAWINPUTDEVICE>();
            uint count = 0;
            Native.GetRegisteredRawInputDevices(null, ref count, size);
            if (count == 0)
                return new List<Native.RAWINPUTDEVICE>();

            var all = new Native.RAWINPUTDEVICE[count];
            uint got = Native.GetRegisteredRawInputDevices(all, ref count, size);
            return got == uint.MaxValue ? new List<Native.RAWINPUTDEVICE>() : new List<Native.RAWINPUTDEVICE>(all.AsSpan(0, (int)got).ToArray());
        }
    }
}
