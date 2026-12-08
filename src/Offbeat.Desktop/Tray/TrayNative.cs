using System;
using System.Runtime.InteropServices;

namespace Offbeat.Desktop.Tray
{
    /// <summary>The shell notification-icon and menu API surface used by <see cref="TrayIcon"/>.</summary>
    internal static unsafe partial class TrayNative
    {
        public const uint WM_NULL = 0x0000;
        public const uint WM_DESTROY = 0x0002;
        public const uint WM_CLOSE = 0x0010;
        public const uint WM_CONTEXTMENU = 0x007B;
        public const uint WM_LBUTTONUP = 0x0202;
        public const uint WM_RBUTTONUP = 0x0205;
        public const uint WM_USER = 0x0400;
        public const uint WM_APP = 0x8000;

        public const uint NIN_SELECT = WM_USER;
        public const uint NIN_KEYSELECT = WM_USER + 1;
        public const uint NIN_BALLOONUSERCLICK = WM_USER + 5;

        public const uint NIM_ADD = 0;
        public const uint NIM_MODIFY = 1;
        public const uint NIM_DELETE = 2;
        public const uint NIM_SETVERSION = 4;
        public const uint NOTIFYICON_VERSION_4 = 4;

        public const uint NIF_MESSAGE = 0x01;
        public const uint NIF_ICON = 0x02;
        public const uint NIF_TIP = 0x04;
        public const uint NIF_INFO = 0x10;
        public const uint NIF_SHOWTIP = 0x80;

        public const uint NIIF_USER = 0x04;
        public const uint NIIF_LARGE_ICON = 0x20;

        public const uint MF_STRING = 0;
        public const uint MF_SEPARATOR = 0x800;
        public const uint TPM_RIGHTBUTTON = 0x0002;
        public const uint TPM_NONOTIFY = 0x0080;
        public const uint TPM_RETURNCMD = 0x0100;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct NOTIFYICONDATAW
        {
            public uint Size;
            public nint Hwnd;
            public uint Id;
            public uint Flags;
            public uint CallbackMessage;
            public nint Icon;
            public fixed char Tip[128];
            public uint State;
            public uint StateMask;
            public fixed char Info[256];
            public uint TimeoutOrVersion;
            public fixed char InfoTitle[64];
            public uint InfoFlags;
            public Guid Item;
            public nint BalloonIcon;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct POINT
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct MSG
        {
            public nint Hwnd;
            public uint Message;
            public nint WParam;
            public nint LParam;
            public uint Time;
            public POINT Pt;
            public uint LPrivate;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct WNDCLASSEXW
        {
            public uint Size;
            public uint Style;
            public nint WndProc;
            public int ClassExtra;
            public int WindowExtra;
            public nint Instance;
            public nint Icon;
            public nint Cursor;
            public nint Background;
            public nint MenuName;
            public nint ClassName;
            public nint IconSmall;
        }

        [LibraryImport("shell32.dll", EntryPoint = "Shell_NotifyIconW")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static partial bool ShellNotifyIcon(uint message, ref NOTIFYICONDATAW data);

        [LibraryImport("user32.dll", SetLastError = true)]
        public static partial ushort RegisterClassExW(in WNDCLASSEXW wc);

        [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static partial bool UnregisterClassW(string className, nint instance);

        [LibraryImport("user32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
        public static partial nint CreateWindowExW(uint exStyle, string className, string? windowName, uint style,
                                                   int x, int y, int width, int height, nint parent, nint menu, nint instance, nint param);

        [LibraryImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static partial bool DestroyWindow(nint hwnd);

        [LibraryImport("user32.dll")]
        public static partial nint DefWindowProcW(nint hwnd, uint msg, nint wParam, nint lParam);

        [LibraryImport("user32.dll")]
        public static partial int GetMessageW(out MSG msg, nint hwnd, uint filterMin, uint filterMax);

        [LibraryImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static partial bool TranslateMessage(in MSG msg);

        [LibraryImport("user32.dll")]
        public static partial nint DispatchMessageW(in MSG msg);

        [LibraryImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static partial bool PostMessageW(nint hwnd, uint msg, nint wParam, nint lParam);

        [LibraryImport("user32.dll")]
        public static partial void PostQuitMessage(int exitCode);

        [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
        public static partial uint RegisterWindowMessageW(string name);

        [LibraryImport("user32.dll")]
        public static partial nint CreatePopupMenu();

        [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static partial bool AppendMenuW(nint menu, uint flags, nuint id, string? text);

        [LibraryImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static partial bool DestroyMenu(nint menu);

        [LibraryImport("user32.dll")]
        public static partial int TrackPopupMenu(nint menu, uint flags, int x, int y, int reserved, nint hwnd, nint rect);

        [LibraryImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static partial bool GetCursorPos(out POINT point);

        /// <summary>
        /// Only for the tray's own hidden window, when the player has just clicked the icon: Windows requires it for
        /// the menu to close when they click elsewhere.
        /// </summary>
        [LibraryImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static partial bool SetForegroundWindow(nint hwnd);

        public const uint ASFW_ANY = unchecked((uint)-1);

        /// <summary>Lets the running Offbeat bring its window forward when the player starts a second copy.</summary>
        [LibraryImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static partial bool AllowSetForegroundWindow(uint processId);

        [LibraryImport("user32.dll", SetLastError = true)]
        public static partial nint CreateIcon(nint instance, int width, int height, byte planes, byte bitsPerPixel, byte* andBits, byte* xorBits);

        [LibraryImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static partial bool DestroyIcon(nint icon);

        [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
        public static partial nint GetModuleHandleW(string? moduleName);

        public static void Copy(string text, char* into, int capacity)
        {
            int length = Math.Min(text.Length, capacity - 1);
            text.AsSpan(0, length).CopyTo(new Span<char>(into, capacity));
            into[length] = '\0';
        }

        public static Exception LastError(string what) =>
            new InvalidOperationException($"{what} failed (Win32 error {Marshal.GetLastPInvokeError()}).");
    }
}
