using System;
using System.Threading;
using ManagedBass;
using NUnit.Framework;
using Offbeat.Core.Timing;
using Offbeat.Game.Audio;

namespace Offbeat.Desktop.Tests.Audio
{
    /// <summary>
    /// Runs the real metronome on the default audio device at zero volume (silent) with BASS configured like
    /// osu-framework, and checks the clock mapping. Skipped where there's no audio device (e.g. CI runners).
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class MetronomeTest
    {
        [SetUp]
        public void SetUp()
        {
            Bass.DeviceBufferLength = 10;
            Bass.UpdatePeriod = 5;
            Bass.PlaybackBufferLength = 100;
            Bass.DeviceNonStop = true;
            Bass.Configure(Configuration.TruePlayPosition, 0);
            Bass.Configure(Configuration.IncludeDefaultDevice, true);

            // Device 1 is BASS's "Default" device (it follows the system default), as osu-framework uses it.
            if (!Bass.GetDeviceInfo(1, out var info) || info.Name != "Default" || !Bass.Init(1))
                Assert.Ignore($"No audio device here ({Bass.LastError}).");
        }

        [TearDown]
        public void TearDown() => Bass.Free();

        [Test]
        public void TestClockMappingOverFifteenSeconds() => run(TimeSpan.FromSeconds(15));

        [Test]
        [Explicit("Acceptance run for #4: five minutes.")]
        public void TestClockMappingOverFiveMinutes() => run(TimeSpan.FromMinutes(5));

        [Test]
        public void TestBeatTimesFollowTempo()
        {
            using var metronome = Metronome.Create(string.Empty);
            metronome.Volume = 0;
            metronome.Start(150, TimeSpan.FromMilliseconds(200));
            waitUntilReady(metronome);

            Assert.That(metronome.TryGetBeatTime(1, out long first), Is.True);
            Assert.That(metronome.TryGetBeatTime(101, out long last), Is.True);
            Assert.That((last - first) / 100.0, Is.EqualTo(400_000_000).Within(400_000_000 * 0.001), "150 BPM is 400 ms per beat, give or take device drift");
        }

        [Test]
        public void TestStartUnmutesBeats()
        {
            using var metronome = Metronome.Create(string.Empty);
            metronome.Volume = 0;
            metronome.BeatVolume = 0;
            metronome.Start(120, TimeSpan.FromMilliseconds(200));
            Assert.That(metronome.BeatVolume, Is.EqualTo(1), "a drill muting the beats mustn't silence the next user");
        }

        [Test]
        public void TestLeadInIsInTheFuture()
        {
            using var metronome = Metronome.Create(string.Empty);
            metronome.Volume = 0;
            waitUntilReady(metronome);

            metronome.Start(120, TimeSpan.FromMilliseconds(300));
            Assert.That(metronome.TryGetBeatTime(0, out long beat0), Is.True);

            Assert.That(beat0 - Clock.Now, Is.InRange(200_000_000, 500_000_000), "beat 0 sounds roughly a lead-in from now");
        }

        [Test]
        public void TestNoBeatTimesWhenStoppedOrNotReady()
        {
            using var metronome = Metronome.Create(string.Empty);
            metronome.Volume = 0;
            metronome.Start(120, TimeSpan.FromMilliseconds(100));
            Assert.That(metronome.TryGetBeatTime(0, out _), Is.False, "clock not ready straight after creation");

            waitUntilReady(metronome);
            Assert.That(metronome.TryGetBeatTime(0, out _), Is.True);

            metronome.Stop();
            Assert.That(metronome.TryGetBeatTime(1, out _), Is.False, "stopped");
        }

        [Test]
        public void TestMissingDeviceFallsBackToDefault()
        {
            // As osu-framework does when the saved device is unplugged.
            using var metronome = Metronome.Create("No such device");
            Assert.That(metronome.Stats.Device, Is.EqualTo("Default"));
        }

        [TestCase(double.NaN)]
        [TestCase(0)]
        [TestCase(5000)]
        public void TestRejectsBadTempo(double bpm)
        {
            using var metronome = Metronome.Create(string.Empty);
            Assert.Throws<ArgumentOutOfRangeException>(() => metronome.Start(bpm, TimeSpan.Zero));
        }

        private static void run(TimeSpan duration)
        {
            using var metronome = Metronome.Create(string.Empty);
            metronome.Volume = 0;
            metronome.Start(120, TimeSpan.FromMilliseconds(200));

            Thread.Sleep(duration);
            var stats = metronome.Stats;
            TestContext.Out.WriteLine($"{duration}: {stats}");

            Assert.That(stats.Lost, Is.False);
            Assert.That(stats.WorstBiasNanos, Is.LessThan(1_000_000), "the mapping's systematic error (drift) stayed under 1 ms");
            Assert.That(stats.Rejected, Is.LessThan(stats.Observations / 100), "under 1% outliers");
            Assert.That(stats.MeasuredSampleRate / stats.SampleRate, Is.EqualTo(1).Within(0.001), "device clock within 0.1% of nominal");
        }

        private static void waitUntilReady(Metronome metronome)
        {
            long deadline = Clock.Now + 5_000_000_000;
            while (!metronome.IsReady && Clock.Now < deadline)
                Thread.Sleep(10);

            Assert.That(metronome.IsReady, Is.True);
        }
    }
}
