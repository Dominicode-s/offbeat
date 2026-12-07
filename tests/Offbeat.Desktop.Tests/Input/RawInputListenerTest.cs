using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading;
using NUnit.Framework;
using Offbeat.Core.Input;
using Offbeat.Desktop.Input;

namespace Offbeat.Desktop.Tests.Input
{
    /// <summary>
    /// End-to-end tests against real Windows Raw Input, using injected F24 key presses (a key no
    /// keyboard has, so the injection is harmless to whatever window has focus).
    /// Skipped where input can't be injected (e.g. no interactive desktop).
    /// </summary>
    [TestFixture]
    [SupportedOSPlatform("windows")]
    [NonParallelizable]
    public partial class RawInputListenerTest
    {
        private const ushort vk_f24 = 0x87;

        [SetUp]
        public void SetUp()
        {
            if (!OperatingSystem.IsWindows())
                Assert.Ignore("Raw Input is Windows-only.");
        }

        [Test]
        public void TestNoDroppedEventsUnderLoad()
        {
            // 1000 presses (2000 events) in bursts at roughly 500 presses per second: far beyond
            // a human stream (30 taps/s is about 450 BPM 1/4 notes).
            const int presses = 1000;
            using var listener = RawInputListener.Start(new RawInputOptions { Mouse = false, ForegroundOnly = false });
            var events = new List<TimedInputEvent>();

            for (int i = 0; i < presses; i += 10)
            {
                inject(10);
                Thread.Sleep(20);
                listener.Drain(events);
            }

            var f24 = waitFor(listener, events, presses * 2);
            TestContext.Out.WriteLine($"stats: {listener.Stats}");

            Assert.That(f24, Has.Count.EqualTo(presses * 2), "every press and release arrives");
            Assert.That(listener.Stats.Dropped, Is.Zero);

            for (int i = 0; i < f24.Count; i++)
            {
                Assert.That(f24[i].Kind, Is.EqualTo(i % 2 == 0 ? InputKind.KeyDown : InputKind.KeyUp), $"event {i} alternates");
                if (i > 0)
                    Assert.That(f24[i].Time, Is.GreaterThanOrEqualTo(f24[i - 1].Time), $"event {i} is in time order");
            }
        }

        [Test]
        public void TestTimestampsAreTakenOnReceipt()
        {
            using var listener = RawInputListener.Start(new RawInputOptions { Mouse = false, ForegroundOnly = false });
            var events = new List<TimedInputEvent>();

            long before = Core.Timing.Clock.Now;
            inject(1);
            var f24 = waitFor(listener, events, 2);
            long after = Core.Timing.Clock.Now;

            Assert.That(f24, Has.Count.EqualTo(2));
            Assert.That(f24[0].Time, Is.InRange(before, after));
            TestContext.Out.WriteLine($"SendInput to timestamp: {(f24[0].Time - before) / 1000.0:0.0} µs");
        }

        [Test]
        public void TestRegistrationIsTakenBack()
        {
            using var listener = RawInputListener.Start(new RawInputOptions { Mouse = false, ForegroundOnly = false });

            // Simulate SDL (or anything else in the process) registering its own keyboard handler.
            nint other = Native.CreateWindowExW(0, "STATIC", null, 0, 0, 0, 0, 0, Native.HWND_MESSAGE, 0, 0, 0);
            Assert.That(other, Is.Not.Zero);

            try
            {
                var steal = new[] { new Native.RAWINPUTDEVICE { UsagePage = 1, Usage = 6, Flags = Native.RIDEV_INPUTSINK, Target = other } };
                Assert.That(Native.RegisterRawInputDevices(steal, 1, (uint)Marshal.SizeOf<Native.RAWINPUTDEVICE>()), Is.True);

                var sw = Stopwatch.StartNew();
                while (listener.Stats.RegistrationsRestored == 0 && sw.Elapsed < TimeSpan.FromSeconds(3))
                    Thread.Sleep(50);

                Assert.That(listener.Stats.RegistrationsRestored, Is.EqualTo(1), "watchdog re-registers");

                var events = new List<TimedInputEvent>();
                inject(1);
                Assert.That(waitFor(listener, events, 2), Has.Count.EqualTo(2), "input flows again");
            }
            finally
            {
                Native.DestroyWindow(other);
            }
        }

        [Test]
        public void TestForegroundOnlyDropsBackgroundInput()
        {
            // The test runner is never the foreground app, so with ForegroundOnly every event is background.
            using var listener = RawInputListener.Start(new RawInputOptions { Mouse = false, ForegroundOnly = true });
            var events = new List<TimedInputEvent>();

            inject(3);
            var sw = Stopwatch.StartNew();
            while (listener.Stats.Background < 6 && sw.Elapsed < TimeSpan.FromSeconds(2))
                Thread.Sleep(20);

            listener.Drain(events);
            if (listener.Stats.Received == 0)
                Assert.Ignore("Injected input never reached Raw Input here (e.g. no interactive desktop session).");

            Assert.That(events.Where(e => e.Code == vk_f24), Is.Empty);
            Assert.That(listener.Stats.Background, Is.GreaterThanOrEqualTo(6));
        }

        private static List<TimedInputEvent> waitFor(RawInputListener listener, List<TimedInputEvent> events, int count)
        {
            var sw = Stopwatch.StartNew();
            while (sw.Elapsed < TimeSpan.FromSeconds(5))
            {
                listener.Drain(events);
                if (events.Count(e => e.Code == vk_f24) >= count)
                    break;

                Thread.Sleep(10);
            }

            var f24 = events.Where(e => e.Code == vk_f24).ToList();
            if (f24.Count == 0 && listener.Stats.Received == 0)
                Assert.Ignore("Injected input never reached Raw Input here (e.g. no interactive desktop session).");

            return f24;
        }

        private static void inject(int presses)
        {
            var inputs = new INPUT[presses * 2];
            for (int i = 0; i < presses; i++)
            {
                inputs[i * 2] = new INPUT { Type = 1, Ki = new KEYBDINPUT { Vk = vk_f24 } };
                inputs[i * 2 + 1] = new INPUT { Type = 1, Ki = new KEYBDINPUT { Vk = vk_f24, Flags = 0x0002 } }; // KEYEVENTF_KEYUP
            }

            uint sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
            if (sent != inputs.Length)
                Assert.Ignore($"Input injection unavailable here (SendInput sent {sent}/{inputs.Length}, error {Marshal.GetLastPInvokeError()}).");
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct KEYBDINPUT
        {
            public ushort Vk;
            public ushort Scan;
            public uint Flags;
            public uint Time;
            public nint ExtraInfo;
        }

        [StructLayout(LayoutKind.Explicit, Size = 40)]
        private struct INPUT
        {
            [FieldOffset(0)]
            public uint Type;

            [FieldOffset(8)]
            public KEYBDINPUT Ki;
        }

        [LibraryImport("user32.dll", SetLastError = true)]
        private static partial uint SendInput(uint count, [In] INPUT[] inputs, int size);
    }
}
