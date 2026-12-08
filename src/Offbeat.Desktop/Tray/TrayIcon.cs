using System;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading;
using Offbeat.Game.Reminders;

namespace Offbeat.Desktop.Tray
{
    /// <summary>
    /// Offbeat's notification-area icon: click to open, right-click for Open and Quit, and notifications (shown by
    /// Windows as toasts). Runs its own hidden window and message loop on a background thread.
    /// </summary>
    [SupportedOSPlatform("windows")]
    internal sealed unsafe class TrayIcon : ITray, IDisposable
    {
        private const uint callback_message = TrayNative.WM_APP + 1;
        private const uint menu_open = 1;
        private const uint menu_quit = 2;

        private static readonly ConcurrentDictionary<nint, TrayIcon> windows = new ConcurrentDictionary<nint, TrayIcon>();
        private static int classCounter;

        private readonly string tooltip;
        private readonly Thread thread;
        private readonly ManualResetEventSlim started = new ManualResetEventSlim();
        private Exception? startupError;
        private uint taskbarCreated;
        private nint hwnd, icon;
        private int disposed;

        public event Action? OpenRequested;

        public event Action? QuitRequested;

        private readonly bool showIcon;
        private volatile bool shown;

        private TrayIcon(string tooltip, bool showIcon)
        {
            this.tooltip = tooltip;
            this.showIcon = showIcon;
            thread = new Thread(run) { Name = "Offbeat tray", IsBackground = true };
        }

        /// <summary>Shows the icon. Throws if it can't be created.</summary>
        /// <param name="tooltip">Shown when the pointer rests on the icon.</param>
        /// <param name="showIcon">False runs the window and thread without adding an icon (for tests).</param>
        public static TrayIcon Start(string tooltip = "Offbeat", bool showIcon = true)
        {
            var tray = new TrayIcon(tooltip, showIcon);
            tray.thread.Start();
            tray.started.Wait();

            if (tray.startupError != null)
            {
                tray.Dispose();
                throw new InvalidOperationException("The tray icon couldn't be created.", tray.startupError);
            }

            return tray;
        }

        public bool IsShown => shown;

        /// <summary>Whether the window thread is still running (for tests).</summary>
        internal bool IsRunning => thread.IsAlive;

        public void Notify(string title, string text)
        {
            nint window = Volatile.Read(ref hwnd);
            if (window == 0)
                return;

            var data = baseData(window);
            data.Flags = TrayNative.NIF_INFO;
            data.InfoFlags = TrayNative.NIIF_USER | TrayNative.NIIF_LARGE_ICON;
            data.BalloonIcon = icon;
            TrayNative.Copy(title, data.InfoTitle, 64);
            TrayNative.Copy(text, data.Info, 256);
            TrayNative.ShellNotifyIcon(TrayNative.NIM_MODIFY, ref data);
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0)
                return;

            nint window = Volatile.Read(ref hwnd);
            if (window != 0)
                TrayNative.PostMessageW(window, TrayNative.WM_CLOSE, 0, 0);
            if (thread.IsAlive && thread != Thread.CurrentThread)
                thread.Join(TimeSpan.FromSeconds(2));
            started.Dispose();
        }

        private void run()
        {
            string className = $"OffbeatTray{Interlocked.Increment(ref classCounter)}";
            nint instance = TrayNative.GetModuleHandleW(null);
            nint classNamePtr = Marshal.StringToHGlobalUni(className);
            bool classRegistered = false;

            try
            {
                try
                {
                    var wc = new TrayNative.WNDCLASSEXW
                    {
                        Size = (uint)sizeof(TrayNative.WNDCLASSEXW),
                        WndProc = (nint)(delegate* unmanaged<nint, uint, nint, nint, nint>)&windowProc,
                        Instance = instance,
                        ClassName = classNamePtr,
                    };

                    if (TrayNative.RegisterClassExW(wc) == 0)
                        throw TrayNative.LastError("RegisterClassEx");
                    classRegistered = true;

                    // A hidden top-level window (not message-only): only those hear that Explorer restarted.
                    nint window = TrayNative.CreateWindowExW(0, className, "Offbeat tray", 0, 0, 0, 0, 0, 0, 0, instance, 0);
                    if (window == 0)
                        throw TrayNative.LastError("CreateWindowEx");

                    windows[window] = this;
                    Volatile.Write(ref hwnd, window);
                    taskbarCreated = TrayNative.RegisterWindowMessageW("TaskbarCreated");
                    icon = createIcon();
                    if (showIcon && !add())
                        throw new InvalidOperationException("Shell_NotifyIcon refused the icon.");
                }
                catch (Exception e)
                {
                    startupError = e;
                    nint window = Volatile.Read(ref hwnd);
                    if (window != 0)
                        destroy(window);
                    return;
                }
                finally
                {
                    started.Set();
                }

                while (TrayNative.GetMessageW(out var msg, 0, 0, 0) > 0)
                {
                    TrayNative.TranslateMessage(msg);
                    TrayNative.DispatchMessageW(msg);
                }
            }
            finally
            {
                if (icon != 0)
                    TrayNative.DestroyIcon(icon);
                if (classRegistered)
                    TrayNative.UnregisterClassW(className, instance);
                Marshal.FreeHGlobal(classNamePtr);
            }
        }

        private static TrayNative.NOTIFYICONDATAW baseData(nint window) => new TrayNative.NOTIFYICONDATAW
        {
            Size = (uint)sizeof(TrayNative.NOTIFYICONDATAW),
            Hwnd = window,
            Id = 1,
        };

        private bool add()
        {
            var data = baseData(hwnd);
            data.Flags = TrayNative.NIF_MESSAGE | TrayNative.NIF_ICON | TrayNative.NIF_TIP | TrayNative.NIF_SHOWTIP;
            data.CallbackMessage = callback_message;
            data.Icon = icon;
            TrayNative.Copy(tooltip, data.Tip, 128);
            if (!TrayNative.ShellNotifyIcon(TrayNative.NIM_ADD, ref data))
            {
                shown = false;
                return false;
            }

            data.TimeoutOrVersion = TrayNative.NOTIFYICON_VERSION_4;
            TrayNative.ShellNotifyIcon(TrayNative.NIM_SETVERSION, ref data);
            shown = true;
            return true;
        }

        private bool stillThere(nint window)
        {
            var data = baseData(window);
            data.Flags = TrayNative.NIF_TIP | TrayNative.NIF_SHOWTIP;
            TrayNative.Copy(tooltip, data.Tip, 128);
            shown = TrayNative.ShellNotifyIcon(TrayNative.NIM_MODIFY, ref data);
            return shown;
        }

        private void destroy(nint window)
        {
            if (shown)
            {
                var data = baseData(window);
                TrayNative.ShellNotifyIcon(TrayNative.NIM_DELETE, ref data);
                shown = false;
            }

            windows.TryRemove(window, out _);
            Volatile.Write(ref hwnd, 0);
            TrayNative.DestroyWindow(window);

            // Directly, not from WM_DESTROY: the window's already out of the lookup, so its procedure won't see that.
            TrayNative.PostQuitMessage(0);
        }

        private void showMenu(nint window, int x, int y)
        {
            nint menu = TrayNative.CreatePopupMenu();
            if (menu == 0)
                return;

            try
            {
                TrayNative.AppendMenuW(menu, TrayNative.MF_STRING, menu_open, "Open Offbeat");
                TrayNative.AppendMenuW(menu, TrayNative.MF_SEPARATOR, 0, null);
                TrayNative.AppendMenuW(menu, TrayNative.MF_STRING, menu_quit, "Quit");

                TrayNative.SetForegroundWindow(window);
                int chosen = TrayNative.TrackPopupMenu(menu, TrayNative.TPM_RETURNCMD | TrayNative.TPM_NONOTIFY | TrayNative.TPM_RIGHTBUTTON, x, y, 0, window, 0);
                TrayNative.PostMessageW(window, TrayNative.WM_NULL, 0, 0);

                if (chosen == menu_open)
                    OpenRequested?.Invoke();
                else if (chosen == menu_quit)
                    QuitRequested?.Invoke();
            }
            finally
            {
                TrayNative.DestroyMenu(menu);
            }
        }

        private nint handle(nint window, uint msg, nint wParam, nint lParam)
        {
            if (msg == callback_message)
            {
                // Version 4: the event is the low word of lParam, and wParam holds the anchor point. Each click also arrives
                // as plain mouse messages (WM_LBUTTONUP, WM_RBUTTONUP), which are left alone so it's only handled once.
                switch ((uint)(lParam & 0xFFFF))
                {
                    case TrayNative.NIN_SELECT:
                    case TrayNative.NIN_KEYSELECT:
                    case TrayNative.NIN_BALLOONUSERCLICK:
                        OpenRequested?.Invoke();
                        break;

                    case TrayNative.WM_CONTEXTMENU:
                        showMenu(window, (short)(wParam & 0xFFFF), (short)((wParam >> 16) & 0xFFFF));
                        break;
                }

                return 0;
            }

            if (msg == taskbarCreated && taskbarCreated != 0)
            {
                // Explorer restarted: the icon has to be added again. Sometimes it survived (then adding fails but
                // modifying works). If it's really gone, bring the window back: hidden with no icon there'd be no way in.
                if (!add() && !stillThere(window))
                    OpenRequested?.Invoke();
                return 0;
            }

            if (msg == TrayNative.WM_CLOSE)
            {
                destroy(window);
                return 0;
            }

            return TrayNative.DefWindowProcW(window, msg, wParam, lParam);
        }

        [UnmanagedCallersOnly]
        private static nint windowProc(nint window, uint msg, nint wParam, nint lParam)
        {
            try
            {
                return windows.TryGetValue(window, out var tray) ? tray.handle(window, msg, wParam, lParam) : TrayNative.DefWindowProcW(window, msg, wParam, lParam);
            }
            catch (Exception e)
            {
                // An exception can't cross back into Windows.
                osu.Framework.Logging.Logger.Error(e, "Tray icon message failed.");
                return 0;
            }
        }

        private static nint createIcon()
        {
            const int size = TrayIconImage.SIZE;
            byte[] colour = TrayIconImage.Pixels();
            byte[] mask = new byte[size * size / 8]; // all zero: the alpha channel decides

            fixed (byte* c = colour)
            fixed (byte* m = mask)
            {
                nint created = TrayNative.CreateIcon(TrayNative.GetModuleHandleW(null), size, size, 1, 32, m, c);
                return created != 0 ? created : throw TrayNative.LastError("CreateIcon");
            }
        }
    }

    /// <summary>The tray icon's picture: the accent-coloured disc with a beat knocked out off-centre.</summary>
    internal static class TrayIconImage
    {
        public const int SIZE = 32;

        /// <summary>32-bit BGRA pixels, top row first.</summary>
        public static byte[] Pixels()
        {
            var pixels = new byte[SIZE * SIZE * 4];
            const double cx = 15.5, cy = 15.5, radius = 14.5, hole_x = 20.5, hole_y = 11.5, hole_radius = 4.5;

            for (int y = 0; y < SIZE; y++)
            {
                for (int x = 0; x < SIZE; x++)
                {
                    // Coverage with a one-pixel soft edge, for antialiasing.
                    double disc = Math.Clamp(radius - Math.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy)) + 0.5, 0, 1);
                    double hole = Math.Clamp(hole_radius - Math.Sqrt((x - hole_x) * (x - hole_x) + (y - hole_y) * (y - hole_y)) + 0.5, 0, 1);
                    double alpha = disc * (1 - hole);

                    int i = (y * SIZE + x) * 4;
                    pixels[i] = 0x4B; // B
                    pixels[i + 1] = 0xCC; // G
                    pixels[i + 2] = 0xF2; // R
                    pixels[i + 3] = (byte)Math.Round(alpha * 255);
                }
            }

            return pixels;
        }
    }
}
