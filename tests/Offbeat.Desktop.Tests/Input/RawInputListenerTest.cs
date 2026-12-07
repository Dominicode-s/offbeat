using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading;
using NUnit.Framework;
using Offbeat.Core.Input;
using Offbeat.Core.Timing;
using Offbeat.Desktop.Input;

namespace Offbeat.Desktop.Tests.Input
{
    /// <summary>
    /// End-to-end tests against real Windows Raw Input, using injected F24 key presses (a key no
    /// keyboard has, so the injection is harmless to whatever window has focus).
    /// </summary>
    /// <remarks>
    /// Where injected input can't reach Raw Input (e.g. no interactive desktop) these tests are skipped
    /// locally but fail on CI (the CI environment variable is set), so CI can't go green without running them.
    /// </remarks>
    [TestFixture]
    [SupportedOSPlatform("windows")]
    [NonParallelizable]
    public partial class RawInputListenerTest
    {
        private const ushort vk_f24 = 0x87;

        private static RawInputOptions foregroundAlways => new RawInputOptions { Mouse = false, ForegroundOnly = true, IsForegroundOverride = () => true };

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
            using var listener = RawInputListener.Start(foregroundAlways);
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
        public void TestForegroundInputPasses()
        {
            using var listener = RawInputListener.Start(foregroundAlways);
            var f24 = waitFor(listener, new List<TimedInputEvent>(), 2, () => inject(1));

            Assert.That(f24.Select(e => e.Kind), Is.EqualTo(new[] { InputKind.KeyDown, InputKind.KeyUp }));
            Assert.That(listener.Stats.Background, Is.Zero);
        }

        [Test]
        public void TestBackgroundPressesAreDropped()
        {
            using var listener = RawInputListener.Start(new RawInputOptions { Mouse = false, ForegroundOnly = true, IsForegroundOverride = () => false });
            var events = new List<TimedInputEvent>();

            inject(3);
            var sw = Stopwatch.StartNew();
            while (listener.Stats.Background < 3 && sw.Elapsed < TimeSpan.FromSeconds(2))
                Thread.Sleep(20);

            listener.Drain(events);
            skipIfNothingArrived(listener);

            Assert.That(events.Where(e => e.Code == vk_f24), Is.Empty, "neither presses nor their releases");
            Assert.That(listener.Stats.Background, Is.EqualTo(3), "counts presses only");
        }

        [Test]
        public void TestTimestampIsTakenOnReceiptNotOnDrain()
        {
            using var listener = RawInputListener.Start(foregroundAlways);

            long before = Clock.Now;
            inject(1);
            Thread.Sleep(200); // drain long after the input arrived
            long drainTime = Clock.Now;
            var f24 = waitFor(listener, new List<TimedInputEvent>(), 2);

            Assert.That(f24, Has.Count.EqualTo(2));
            long latency = f24[0].Time - before;
            TestContext.Out.WriteLine($"SendInput to timestamp: {latency / 1000.0:0.0} µs");

            Assert.That(f24[0].Time, Is.GreaterThanOrEqualTo(before));
            Assert.That(latency, Is.LessThan(100_000_000), "stamped within 100 ms of injection (generous for loaded CI runners)");
            Assert.That(drainTime - f24[0].Time, Is.GreaterThan(100_000_000), "not stamped at drain time");
            Assert.That(listener.Stats.Errors, Is.Zero);
        }

        [Test]
        public void TestGcDuringWaitIsFlagged()
        {
            // No watchdog ticks, so nothing else ends the wait between the GC and the press.
            using var listener = RawInputListener.Start(foregroundAlways with { WatchdogIntervalMs = 60_000 });
            Thread.Sleep(50); // let the listener block in GetMessage

            GC.Collect(0, GCCollectionMode.Forced, blocking: true);
            var f24 = waitFor(listener, new List<TimedInputEvent>(), 2, () => inject(1));

            // Only the press is asserted: another thread in the test host could trigger a GC before the release.
            Assert.That(f24[0].Caveats.HasFlag(TimedInputCaveats.GcDuringWait), Is.True, "the press waited through a GC");
            Assert.That(listener.Stats.GcDuringWait, Is.GreaterThanOrEqualTo(1));
        }

        [Test]
        public void TestRegistrationIsTakenBackOnce()
        {
            using var listener = RawInputListener.Start(foregroundAlways);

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

                var f24 = waitFor(listener, new List<TimedInputEvent>(), 2, () => inject(1));
                Assert.That(f24, Has.Count.EqualTo(2), "input flows again");

                Thread.Sleep(1200); // two more watchdog ticks
                Assert.That(listener.Stats.RegistrationsRestored, Is.EqualTo(1), "no fighting once restored");
            }
            finally
            {
                Native.DestroyWindow(other);
            }
        }

        private static List<TimedInputEvent> waitFor(RawInputListener listener, List<TimedInputEvent> events, int count, Action? send = null)
        {
            send?.Invoke();

            var sw = Stopwatch.StartNew();
            while (sw.Elapsed < TimeSpan.FromSeconds(5))
            {
                listener.Drain(events);
                if (events.Count(e => e.Code == vk_f24) >= count)
                    break;

                Thread.Sleep(10);
            }

            var f24 = events.Where(e => e.Code == vk_f24).ToList();
            if (f24.Count == 0)
                skipIfNothingArrived(listener);

            return f24;
        }

        private static void skipIfNothingArrived(RawInputListener listener)
        {
            if (listener.Stats.Received > 0)
                return;

            unavailable("Injected input never reached Raw Input here (e.g. no interactive desktop session).");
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
                unavailable($"Input injection unavailable here (SendInput sent {sent}/{inputs.Length}, error {Marshal.GetLastPInvokeError()}).");
        }

        private static void unavailable(string reason)
        {
            if (Environment.GetEnvironmentVariable("CI") == "true")
                Assert.Fail(reason);

            Assert.Ignore(reason);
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
