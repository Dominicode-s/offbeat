using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading;
using ManagedBass;
using NUnit.Framework;
using Offbeat.Core.Drills;
using Offbeat.Core.Input;
using Offbeat.Desktop.Input;
using Offbeat.Game.Audio;
using Offbeat.Game.Drills;
using TimingClock = Offbeat.Core.Timing.Clock;

namespace Offbeat.Desktop.Tests.EndToEnd
{
    /// <summary>
    /// A stream drill played by a machine through the real chain (silent metronome, Raw Input listener, drill clock and
    /// judge): presses injected 10 ms after every note. Judged on input timestamps, every note is a 300 and the mean error
    /// is that 10 ms; judged on frame time it couldn't be. Replaying the log gives the same judgements.
    /// </summary>
    /// <remarks>Skipped without an audio device (CI). Sends F24 presses, a key no keyboard has.</remarks>
    [TestFixture]
    [NonParallelizable]
    [SupportedOSPlatform("windows")]
    public partial class DrillChainTest
    {
        private const ushort vk_f24 = 0x87;
        private const long late_by = 10_000_000;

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
        public void TestMachinePlayerIsJudgedOnItsTimestamps()
        {
            using var metronome = Metronome.Create(string.Empty);
            metronome.Volume = 0;
            using var listener = RawInputListener.Start(new RawInputOptions { Mouse = false, ForegroundOnly = true, IsForegroundOverride = () => true });

            var sw = Stopwatch.StartNew();
            while (!metronome.IsReady && sw.Elapsed < TimeSpan.FromSeconds(5))
                Thread.Sleep(10);
            Assert.That(metronome.IsReady, Is.True);

            var spec = new StreamDrill { Bpm = 200, Notes = 96, TapStyle = TapStyle.Any };
            var chart = spec.Generate();
            var keys = new DrillKeys(vk_f24, DrillKeys.VK_X);
            var judge = new DrillJudge(chart, new HitWindows(8));
            var clock = new DrillClock(metronome);
            var events = new List<TimedInputEvent>();

            metronome.Start(spec.Bpm, TimeSpan.FromMilliseconds(300));

            foreach (var note in chart.Notes)
            {
                // Wait for the note's time on the audio clock, as the player schedules it.
                while (!clock.TryGetChartTime(TimingClock.Now, out _))
                    Thread.Sleep(1);
                clock.TryGetChartTime(0, out long minusOrigin);
                long target = note.TimeNanos - minusOrigin + late_by;

                while (target - TimingClock.Now > 15_000_000)
                    Thread.Sleep(1);
                while (TimingClock.Now < target)
                {
                }

                inject();

                // Judge as the player does: drain, map the key, chart time from the audio clock.
                Thread.Sleep(3);
                events.Clear();
                listener.Drain(events);
                foreach (var e in events)
                {
                    if (keys.Map(e) is TapKey key && clock.TryGetTapTime(e.Time, out long time))
                        judge.Tap(new DrillTap(time, key));
                }
            }

            Thread.Sleep(50);
            events.Clear();
            listener.Drain(events);
            foreach (var e in events)
            {
                if (keys.Map(e) is TapKey key && clock.TryGetTapTime(e.Time, out long time))
                    judge.Tap(new DrillTap(time, key));
            }

            metronome.Stop();
            judge.Finish();
            var stats = judge.Stats;
            var replay = DrillJudge.Replay(chart, new HitWindows(8), judge.Taps);

            TestContext.Out.WriteLine($"{stats.Great}/{stats.Ok}/{stats.Meh}/{stats.Miss}: mean {stats.MeanErrorMs:+0.000} ms, UR {stats.UnstableRate:0.00}");

            Assert.Multiple(() =>
            {
                Assert.That(stats.Great, Is.EqualTo(chart.Notes.Count), "every note a 300");
                Assert.That(stats.MeanErrorMs, Is.EqualTo(late_by / 1e6).Within(1.5), "the 10 ms it was late by");
                Assert.That(stats.UnstableRate, Is.LessThan(15), "well under a frame's worth of spread");
                Assert.That(replay.Judgements, Is.EqualTo(judge.Judgements), "replay matches");
                Assert.That(judge.Taps.Select(t => t.TimeNanos), Is.Ordered);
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
