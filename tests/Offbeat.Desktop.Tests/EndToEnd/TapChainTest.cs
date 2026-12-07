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
    /// The whole timing chain with the human taken out: the real metronome (silent) and the real Raw Input listener,
    /// with a key press injected at each beat's predicted time, scored the way the tap test scores a player.
    /// </summary>
    /// <remarks>
    /// Injection and scoring both use the same audio clock mapping, so this proves the chain is consistent and measures
    /// the input stack's latency and jitter (SendInput to timestamp); it can't detect a constant error in the mapping
    /// itself, and it isn't the plan's human repeat-run check (that's the tap test on the Timing screen).
    /// Needs an audio device and input injection, so it's skipped on CI runners (no audio). It sends F24 presses, a key
    /// no keyboard has.
    /// </remarks>
    [TestFixture]
    [NonParallelizable]
    [SupportedOSPlatform("windows")]
    public partial class TapChainTest
    {
        private const ushort vk_f24 = 0x87;
        private const double bpm = 120;
        private const int beats = 24;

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
        public void TestRepeatedRunsAgree()
        {
            using var metronome = Metronome.Create(string.Empty);
            metronome.Volume = 0;
            using var listener = RawInputListener.Start(new RawInputOptions { Mouse = false, ForegroundOnly = true, IsForegroundOverride = () => true });

            var deadline = Stopwatch.StartNew();
            while (!metronome.IsReady && deadline.Elapsed < TimeSpan.FromSeconds(5))
                Thread.Sleep(10);
            Assert.That(metronome.IsReady, Is.True);

            var runs = new List<HitErrorStats>();
            for (int run = 0; run < 3; run++)
            {
                var stats = tapAlong(metronome, listener);
                runs.Add(stats);
                TestContext.Out.WriteLine($"run {run + 1}: {stats.Count} taps, mean {stats.MeanNanos / 1e6:+0.000;-0.000} ms, sd {stats.StandardDeviationNanos / 1e6:0.000} ms, UR {stats.UnstableRate:0.00}");
            }

            double spread = RunComparison.RangeOfMeansNanos(runs);
            TestContext.Out.WriteLine($"range of means {spread / 1e6:0.000} ms");

            Assert.Multiple(() =>
            {
                foreach (var stats in runs)
                {
                    Assert.That(stats.Count, Is.EqualTo(beats - 4), "every tap counted after the warm-up");
                    Assert.That(Math.Abs(stats.MeanNanos), Is.LessThan(3_000_000), "the system itself adds under 3 ms");
                }

                Assert.That(spread, Is.LessThan(1_000_000), "repeat runs agree far within the plan's 3 ms");
            });
        }

        private static HitErrorStats tapAlong(Metronome metronome, RawInputListener listener)
        {
            var session = new TapSession(warmUpTaps: 4);
            var events = new List<TimedInputEvent>();
            listener.Drain(events);
            events.Clear();

            metronome.Start(bpm, TimeSpan.FromMilliseconds(300));
            double interval = 60e9 / bpm;

            for (int beat = 0; beat < beats; beat++)
            {
                Assert.That(metronome.TryGetBeatTime(beat, out long beatTime), Is.True);

                // Sleep most of the way, then spin to the beat: the injection time is the "player". Sleep only while more
                // than 20 ms away, so even a coarse (15.6 ms) system timer can't make it overshoot.
                while (beatTime - TimingClock.Now > 20_000_000)
                    Thread.Sleep(1);
                while (TimingClock.Now < beatTime)
                {
                }

                inject();
            }

            Thread.Sleep(100);
            listener.Drain(events);

            // Scored exactly as the tap test scores a player: each press against its nearest beat on the audio clock.
            foreach (var e in events)
            {
                if (e.Code == vk_f24 && e.IsPress && metronome.TryGetNearestBeat(e.Time, out long beat, out long beatTime))
                    session.Add(e.Time, beat, beatTime, interval);
            }

            metronome.Stop();
            return session.Stats;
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
