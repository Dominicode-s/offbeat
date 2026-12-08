using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading;
using ManagedBass;
using NUnit.Framework;
using Offbeat.Core.Input;
using Offbeat.Core.Scoring;
using Offbeat.Desktop.Input;
using Offbeat.Game.Audio;
using TimingClock = Offbeat.Core.Timing.Clock;

namespace Offbeat.Desktop.Tests.EndToEnd
{
    /// <summary>
    /// An offset test played by a machine through the real chain (silent metronome, Raw Input listener, scoring rules):
    /// presses injected a fixed 15 ms after each beat. The test must stop by its rules and report that 15 ms (plus the
    /// input stack's sub-millisecond latency).
    /// </summary>
    /// <remarks>Skipped without an audio device (CI). Sends F24 presses, a key no keyboard has.</remarks>
    [TestFixture]
    [NonParallelizable]
    [SupportedOSPlatform("windows")]
    public partial class OffsetSessionChainTest
    {
        private const ushort vk_f24 = 0x87;
        private const long late_by = 15_000_000;

        [SetUp]
        public void SetUp()
        {
            if (!OperatingSystem.IsWindows())
                Assert.Ignore("Windows only.");

            Bass.DeviceBufferLength = 10;
            Bass.UpdatePeriod = 5;
            Bass.PlaybackBufferLength = 100;
            Bass.DeviceNonStop = true;
            Bass.Configure(Configuration.TruePlayPosition, 0);
            Bass.Configure(Configuration.IncludeDefaultDevice, true);

            if (!Bass.GetDeviceInfo(1, out var info) || info.Name != "Default" || !Bass.Init(1))
                Assert.Ignore($"No audio device here ({Bass.LastError}).");
        }

        [TearDown]
        public void TearDown() => Bass.Free();

        [Test]
        public void TestMachinePlayerGetsItsOffset()
        {
            using var metronome = Metronome.Create(string.Empty);
            metronome.Volume = 0;
            using var listener = RawInputListener.Start(new RawInputOptions { Mouse = false, ForegroundOnly = true, IsForegroundOverride = () => true });

            var sw = Stopwatch.StartNew();
            while (!metronome.IsReady && sw.Elapsed < TimeSpan.FromSeconds(5))
                Thread.Sleep(10);
            Assert.That(metronome.IsReady, Is.True);

            // Fast to keep the test short; Combined mode allows it, and the mode doesn't change how taps are scored.
            const double bpm = 180;
            var session = new OffsetTestSession(OffsetTestMode.Combined, bpm);
            metronome.Start(bpm, TimeSpan.FromMilliseconds(300));
            var events = new List<TimedInputEvent>();

            for (int beat = 0; beat < 200 && !session.IsComplete; beat++)
            {
                Assert.That(metronome.TryGetBeatTime(beat, out long beatTime), Is.True);
                long target = beatTime + late_by;

                while (target - TimingClock.Now > 20_000_000)
                    Thread.Sleep(1);
                while (TimingClock.Now < target)
                {
                }

                inject();

                // Score as the screen does: drain, match to the nearest beat.
                Thread.Sleep(5);
                events.Clear();
                listener.Drain(events);
                foreach (var e in events)
                {
                    if (e.Code == vk_f24 && e.IsPress && metronome.TryGetNearestBeat(e.Time, out long b, out long bt))
                        session.Add(e.Time, b, bt);
                }
            }

            metronome.Stop();
            var analysis = session.Analysis;
            TestContext.Out.WriteLine($"stopped after {session.Counted} counted taps: mean {analysis.Stats.MeanNanos / 1e6:+0.000} ms, "
                                      + $"UR {analysis.Stats.UnstableRate:0.00}, ±{analysis.ConfidenceHalfWidthNanos / 1e6:0.000} ms, settled {analysis.Settled}");

            Assert.Multiple(() =>
            {
                Assert.That(session.IsComplete, Is.True);
                Assert.That(session.Counted, Is.EqualTo(OffsetTestRules.DEFAULT.MinTaps), "a machine is consistent enough to stop at the minimum");
                Assert.That(analysis.Stats.MeanNanos, Is.EqualTo(late_by).Within(1_500_000), "reports the 15 ms it was late by");
                Assert.That(analysis.Settled, Is.True);
            });
        }

        private static void inject()
        {
            var inputs = new[]
            {
                new INPUT { Type = 1, Ki = new KEYBDINPUT { Vk = vk_f24 } },
                new INPUT { Type = 1, Ki = new KEYBDINPUT { Vk = vk_f24, Flags = 0x0002 } },
            };

            if (SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>()) != inputs.Length)
                Assert.Ignore("Input injection unavailable here.");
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
