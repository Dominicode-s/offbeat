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
        /// Only accept presses while Offbeat is the foreground app, so nothing typed into osu! or anywhere
        /// else is ever recorded. Only tests should turn this off.
        /// </summary>
        public bool ForegroundOnly { get; init; } = true;

        public int BufferSize { get; init; } = 4096;

        /// <summary>Receives diagnostic messages (called from the listener thread).</summary>
        public Action<string>? Log { get; init; }

        /// <summary>Test seam: how often the registration and held keys are checked.</summary>
        internal uint WatchdogIntervalMs { get; init; } = 500;

        /// <summary>Test seam: replaces the "is Offbeat in the foreground" check.</summary>
        internal Func<bool>? IsForegroundOverride { get; init; }
    }

    /// <summary>
    /// Captures keyboard and mouse button events through Windows Raw Input on a dedicated thread,
    /// stamping each with <see cref="Clock.Now"/> as soon as it's read from the message queue.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Raw Input registration is per process and per device type: whoever registers last receives the
    /// input. SDL (used by osu-framework) must therefore not register its own keyboard or mouse raw input:
    /// see <c>Program.Main</c>. As a safety net, a watchdog checks the registration every
    /// <see cref="RawInputOptions.WatchdogIntervalMs"/> (500 ms) and takes it back if something else has claimed it, counting
    /// each occurrence in <see cref="TimedInputStats.RegistrationsRestored"/>.
    /// </para>
    /// <para>
    /// The same tick reconciles held keys with Windows' physical key state, so releases lost to the lock screen,
    /// UAC prompts or unplugged devices don't leave keys stuck.
    /// </para>
    /// <para>
    /// The timestamp is taken in managed code straight after GetMessage returns. If a garbage collection is
    /// running at that moment the thread can't resume until it ends, so the stamp may be late by the pause.
    /// The thread allocates nothing while running so it never triggers a collection itself, and events whose
    /// wait overlapped one are flagged <see cref="TimedInputCaveats.GcDuringWait"/>.
    /// </para>
    /// </remarks>
    [SupportedOSPlatform("windows")]
    public sealed class RawInputListener : ITimedInputSource, IDisposable
    {
        private const uint wm_stop = Native.WM_APP + 1;
        private const nuint watchdog_timer_id = 1;

        private static int classCounter;

        private static readonly uint device_size = (uint)Marshal.SizeOf<Native.RAWINPUTDEVICE>();
        private static readonly Func<ushort, bool> is_physically_down = vk => (Native.GetAsyncKeyState(vk) & 0x8000) != 0;

        private readonly RawInputOptions options;
        private readonly SpscRing<TimedInputEvent> ring;
        private readonly KeyRepeatFilter repeatFilter = new KeyRepeatFilter();
        private readonly PressBalancer balancer = new PressBalancer();
        private readonly List<TimedInputEvent> synthetic = new List<TimedInputEvent>();
        private readonly Thread thread;
        private readonly ManualResetEventSlim started = new ManualResetEventSlim();
        private readonly uint processId = (uint)Environment.ProcessId;

        private Native.RAWINPUTDEVICE[] registration = Array.Empty<Native.RAWINPUTDEVICE>();
        private Native.RAWINPUTDEVICE[] registeredBuffer = new Native.RAWINPUTDEVICE[8];

        private Exception? startupError;
        private nint hwnd; // set and cleared by the listener thread; read by Dispose
        private readonly Func<(nint Device, int Key), bool> isKeyHeld;

        // Written only by the listener thread; read from anywhere through Stats.
        private long received, queued, repeats, background, restored, gcDuringWait, syntheticReleases, errors;

        private RawInputListener(RawInputOptions options)
        {
            this.options = options;
            ring = new SpscRing<TimedInputEvent>(options.BufferSize);
            isKeyHeld = repeatFilter.IsHeld;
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
            // The parser and the header size passed to GetRawInputData assume the 64-bit RAWINPUT layout.
            if (!Environment.Is64BitProcess)
                throw new PlatformNotSupportedException("Precise input requires a 64-bit process.");

            var listener = new RawInputListener(options ?? new RawInputOptions());
            listener.thread.Start();
            listener.started.Wait();

            if (listener.startupError != null)
            {
                listener.Dispose();
                throw new InvalidOperationException("Raw input listener failed to start.", listener.startupError);
            }

            return listener;
        }

        public void Drain(List<TimedInputEvent> into) => ring.DrainTo(into);

        public TimedInputStats Stats => new TimedInputStats(
            Interlocked.Read(ref received),
            Interlocked.Read(ref queued),
            ring.Dropped,
            Interlocked.Read(ref repeats),
            Interlocked.Read(ref background),
            Interlocked.Read(ref restored),
            Interlocked.Read(ref gcDuringWait),
            Interlocked.Read(ref syntheticReleases),
            Interlocked.Read(ref errors));

        public void Dispose()
        {
            nint window = Volatile.Read(ref hwnd);
            if (window != 0)
                Native.PostMessageW(window, wm_stop, 0, 0);

            if (thread.IsAlive)
                thread.Join(TimeSpan.FromSeconds(2));
        }

        private void run()
        {
            string? className = null;
            nint instance = 0;
            nint classNamePtr = 0;
            bool classRegistered = false;

            try
            {
                try
                {
                    className = $"OffbeatRawInput{Interlocked.Increment(ref classCounter)}";
                    instance = Native.GetModuleHandleW(null);
                    classNamePtr = Marshal.StringToHGlobalUni(className);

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

                    nint window = Native.CreateWindowExW(0, className, null, 0, 0, 0, 0, 0, Native.HWND_MESSAGE, 0, instance, 0);
                    if (window == 0)
                        throw Native.LastError("CreateWindowEx");

                    Volatile.Write(ref hwnd, window);
                    registration = devices(Native.RIDEV_INPUTSINK, window);
                    register();

                    if (Native.SetTimer(window, watchdog_timer_id, options.WatchdogIntervalMs, 0) == 0)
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
                nint window = Volatile.Read(ref hwnd);

                if (window != 0)
                {
                    unregister(window);
                    Native.KillTimer(window, watchdog_timer_id);
                    Volatile.Write(ref hwnd, 0);
                    Native.DestroyWindow(window);
                }

                if (classRegistered)
                    Native.UnregisterClassW(className!, instance);

                if (classNamePtr != 0)
                    Marshal.FreeHGlobal(classNamePtr);
            }
        }

        private unsafe void messageLoop()
        {
            // 64 bytes covers RAWINPUT for keyboard (40) and mouse (48) on 64-bit Windows.
            byte* buffer = stackalloc byte[64];
            Span<TimedInputEvent> parsed = stackalloc TimedInputEvent[RawInputParser.MAX_EVENTS];

            // Total GC pause time as of the previous stamp. Covers both the wait and the handling of the previous
            // message: a GC during handling also delays the stamp of input queued meanwhile.
            long gcMark = GC.GetTotalPauseDuration().Ticks;

            while (true)
            {
                int result = Native.GetMessageW(out var msg, 0, 0, 0);
                // Stamp first, before any other work.
                long now = Clock.Now;
                long gcNow = GC.GetTotalPauseDuration().Ticks;
                bool gcDuringWait = gcNow != gcMark;
                gcMark = gcNow;

                if (result <= 0)
                    return; // WM_QUIT or error

                try
                {
                    switch (msg.Message)
                    {
                        case Native.WM_INPUT:
                            handleInput(msg.LParam, now, gcDuringWait, buffer, parsed);
                            break;

                        case Native.WM_TIMER when msg.WParam == (nint)watchdog_timer_id:
                            watchdogTick(now);
                            continue; // timer messages need no default handling

                        case wm_stop:
                            return;
                    }
                }
                catch (Exception e)
                {
                    // An unhandled exception on this thread would take the whole app down. Count it, log the first, carry on.
                    if (Interlocked.Increment(ref errors) == 1)
                        log($"Raw input listener error (further errors are only counted): {e}");
                }

                // For WM_INPUT, DefWindowProc lets the system clean up the raw input data.
                Native.DispatchMessageW(msg);
            }
        }

        private unsafe void handleInput(nint rawInput, long now, bool gcDuringWait, byte* buffer, Span<TimedInputEvent> parsed)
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
            var caveats = gcDuringWait ? TimedInputCaveats.GcDuringWait : TimedInputCaveats.None;

            for (int i = 0; i < count; i++)
            {
                var e = parsed[i] with { Caveats = caveats };

                // The repeat filter sees every event so it knows which keys are held, even in the background.
                if (!repeatFilter.ShouldPass(e))
                {
                    Interlocked.Increment(ref repeats);
                    continue;
                }

                if (!balancer.ShouldPass(e, foreground))
                {
                    if (e.IsPress)
                        Interlocked.Increment(ref background);
                    continue;
                }

                push(e);
            }
        }

        private void push(in TimedInputEvent e)
        {
            if (!ring.TryPush(e))
                return;

            Interlocked.Increment(ref queued);
            if ((e.Caveats & TimedInputCaveats.GcDuringWait) != 0)
                Interlocked.Increment(ref gcDuringWait);
            if ((e.Caveats & TimedInputCaveats.SyntheticRelease) != 0)
                Interlocked.Increment(ref syntheticReleases);
        }

        private void watchdogTick(long now)
        {
            // WM_TIMER is only delivered when no other messages are queued, but raw input can arrive in between.
            // If any is pending, a release may be in flight: reconcile on a later tick instead.
            if ((Native.GetQueueStatus(Native.QS_RAWINPUT) >> 16) == 0)
            {
                // Releases lost to the secure desktop (lock screen, UAC) or unplugged devices.
                // The filter decides which keys are released (reading each key's state once); the balancer follows
                // its decision, so the two can't disagree.
                repeatFilter.ForgetReleased(is_physically_down, now);
                synthetic.Clear();
                balancer.ReleaseLost(isKeyHeld, is_physically_down, now, synthetic);

                foreach (var e in synthetic)
                    push(e);
            }

            checkRegistration();
        }

        private bool isForeground()
        {
            if (options.IsForegroundOverride != null)
                return options.IsForegroundOverride();

            nint foreground = Native.GetForegroundWindow();
            if (foreground == 0)
                return false;

            Native.GetWindowThreadProcessId(foreground, out uint pid);
            return pid == processId;
        }

        private Native.RAWINPUTDEVICE[] devices(uint flags, nint target)
        {
            int n = (options.Keyboard ? 1 : 0) + (options.Mouse ? 1 : 0);
            var list = new Native.RAWINPUTDEVICE[n];
            int i = 0;

            if (options.Keyboard)
                list[i++] = new Native.RAWINPUTDEVICE { UsagePage = Native.HID_USAGE_PAGE_GENERIC, Usage = Native.HID_USAGE_GENERIC_KEYBOARD, Flags = flags, Target = target };
            if (options.Mouse)
                list[i] = new Native.RAWINPUTDEVICE { UsagePage = Native.HID_USAGE_PAGE_GENERIC, Usage = Native.HID_USAGE_GENERIC_MOUSE, Flags = flags, Target = target };

            return list;
        }

        private void register()
        {
            // INPUTSINK: receive input even though this message-only window is never the foreground
            // window. Whether Offbeat itself is in the foreground is checked per event instead.
            if (registration.Length > 0 && !Native.RegisterRawInputDevices(registration, (uint)registration.Length, device_size))
                throw Native.LastError("RegisterRawInputDevices");
        }

        private void unregister(nint window)
        {
            // Only remove registrations that are still ours, so we never tear down someone else's.
            int count = readRegistered();
            if (count < 0)
                return;

            foreach (var d in registration)
            {
                if (!isRegisteredTo(count, d.UsagePage, d.Usage, window))
                    continue;

                var remove = new[] { d with { Flags = Native.RIDEV_REMOVE, Target = 0 } };
                Native.RegisterRawInputDevices(remove, 1, device_size);
            }
        }

        private void checkRegistration()
        {
            int count = readRegistered();
            if (count < 0)
                return; // couldn't read the list this time; check again next tick

            foreach (var wanted in registration)
            {
                if (isRegisteredTo(count, wanted.UsagePage, wanted.Usage, wanted.Target))
                    continue;

                try
                {
                    register();
                    Interlocked.Increment(ref restored);
                    log($"Raw input registration for usage {wanted.UsagePage:X}/{wanted.Usage:X} was taken by another window and has been restored. "
                        + "Something else in the process (probably SDL) is using Raw Input; input during the gap was lost.");
                }
                catch (InvalidOperationException)
                {
                    // Try again on the next tick.
                }

                return;
            }
        }

        private bool isRegisteredTo(int count, ushort usagePage, ushort usage, nint target)
        {
            for (int i = 0; i < count; i++)
            {
                var r = registeredBuffer[i];
                if (r.UsagePage == usagePage && r.Usage == usage && r.Target == target)
                    return true;
            }

            return false;
        }

        /// <summary>Reads the process's registrations into <see cref="registeredBuffer"/>.</summary>
        /// <returns>How many were read, or -1 if they couldn't be read.</returns>
        private int readRegistered()
        {
            // The list can change between asking for its size and reading it, so retry a few times.
            for (int attempt = 0; attempt < 3; attempt++)
            {
                uint capacity = (uint)registeredBuffer.Length;
                uint got = Native.GetRegisteredRawInputDevices(registeredBuffer, ref capacity, device_size);

                if (got != uint.MaxValue)
                    return (int)got;

                // On ERROR_INSUFFICIENT_BUFFER, capacity now holds the required size.
                if (capacity > registeredBuffer.Length)
                    registeredBuffer = new Native.RAWINPUTDEVICE[capacity];
            }

            return -1;
        }

        private void log(string message)
        {
            try
            {
                options.Log?.Invoke(message);
            }
            catch
            {
                // Logging must never take the listener down (e.g. during shutdown).
            }
        }
    }
}
