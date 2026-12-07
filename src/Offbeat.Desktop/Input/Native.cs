using System;
using System.Runtime.InteropServices;

namespace Offbeat.Desktop.Input
{
    /// <summary>The user32 Raw Input and window API surface used by <see cref="RawInputListener"/>.</summary>
    internal static partial class Native
    {
        public const uint WM_INPUT = 0x00FF;
        public const uint WM_TIMER = 0x0113;
        public const uint WM_APP = 0x8000;

        public const uint QS_RAWINPUT = 0x0400;

        public const uint RID_INPUT = 0x10000003;
        public const uint RIM_TYPEMOUSE = 0;
        public const uint RIM_TYPEKEYBOARD = 1;

        public const uint RIDEV_REMOVE = 0x00000001;
        public const uint RIDEV_INPUTSINK = 0x00000100;

        public const ushort HID_USAGE_PAGE_GENERIC = 0x01;
        public const ushort HID_USAGE_GENERIC_MOUSE = 0x02;
        public const ushort HID_USAGE_GENERIC_KEYBOARD = 0x06;

        /// <summary>Parent for message-only windows.</summary>
        public static readonly nint HWND_MESSAGE = -3;

        [StructLayout(LayoutKind.Sequential)]
        public struct RAWINPUTDEVICE
        {
            public ushort UsagePage;
            public ushort Usage;
            public uint Flags;
            public nint Target;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct MSG
        {
            public nint Hwnd;
            public uint Message;
            public nint WParam;
            public nint LParam;
            public uint Time;
            public int PtX;
            public int PtY;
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

        [LibraryImport("user32.dll", SetLastError = true)]
        public static partial ushort RegisterClassExW(in WNDCLASSEXW wc);

        [LibraryImport("user32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static partial bool UnregisterClassW(string className, nint instance);

        [LibraryImport("user32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
        public static partial nint CreateWindowExW(uint exStyle, string className, string? windowName, uint style,
                                                   int x, int y, int width, int height, nint parent, nint menu, nint instance, nint param);

        [LibraryImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static partial bool DestroyWindow(nint hwnd);

        [LibraryImport("user32.dll", SetLastError = true)]
        public static partial int GetMessageW(out MSG msg, nint hwnd, uint filterMin, uint filterMax);

        [LibraryImport("user32.dll")]
        public static partial nint DispatchMessageW(in MSG msg);

        [LibraryImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static partial bool PostMessageW(nint hwnd, uint msg, nint wParam, nint lParam);

        [LibraryImport("user32.dll", SetLastError = true)]
        public static partial nuint SetTimer(nint hwnd, nuint id, uint elapseMs, nint timerProc);

        [LibraryImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static partial bool KillTimer(nint hwnd, nuint id);

        [LibraryImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static partial bool RegisterRawInputDevices([In] RAWINPUTDEVICE[] devices, uint count, uint size);

        [LibraryImport("user32.dll", SetLastError = true)]
        public static partial uint GetRegisteredRawInputDevices([Out] RAWINPUTDEVICE[]? devices, ref uint count, uint size);

        [LibraryImport("user32.dll", SetLastError = true)]
        public static unsafe partial uint GetRawInputData(nint rawInput, uint command, void* data, ref uint size, uint headerSize);

        [LibraryImport("user32.dll")]
        public static partial nint GetForegroundWindow();

        /// <summary>High word: message types currently in the queue.</summary>
        [LibraryImport("user32.dll")]
        public static partial uint GetQueueStatus(uint flags);

        /// <summary>Physical key or mouse button state (mouse buttons are physical, regardless of a left/right swap).</summary>
        [LibraryImport("user32.dll")]
        public static partial short GetAsyncKeyState(int vk);

        [LibraryImport("user32.dll")]
        public static partial uint GetWindowThreadProcessId(nint hwnd, out uint processId);

        [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
        public static partial nint GetModuleHandleW(string? moduleName);

        /// <summary>
        /// Address of DefWindowProcW, used directly as the window procedure so no managed callback
        /// sits in the message path. All handling happens in the message loop.
        /// </summary>
        public static nint DefWindowProcAddress { get; } =
            NativeLibrary.GetExport(NativeLibrary.Load("user32.dll"), "DefWindowProcW");

        public static Exception LastError(string what) =>
            new InvalidOperationException($"{what} failed (Win32 error {Marshal.GetLastPInvokeError()}).");
    }
}
