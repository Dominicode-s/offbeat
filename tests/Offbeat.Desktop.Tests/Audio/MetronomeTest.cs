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

            if (!Bass.Init(-1))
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
            using var metronome = Metronome.Create();
            metronome.Volume = 0;
            metronome.Start(150, TimeSpan.FromMilliseconds(200));
            waitUntilReady(metronome);

            double interval = metronome.TimeOfBeat(101) - metronome.TimeOfBeat(1);
            Assert.That(interval / 100, Is.EqualTo(400_000_000).Within(400_000_000 * 0.001), "150 BPM is 400 ms per beat, give or take device drift");
        }

        [Test]
        public void TestLeadInIsInTheFuture()
        {
            using var metronome = Metronome.Create();
            metronome.Volume = 0;
            waitUntilReady(metronome);

            metronome.Start(120, TimeSpan.FromMilliseconds(300));
            long beat0 = metronome.TimeOfBeat(0);
            long now = Clock.Now;

            Assert.That(beat0 - now, Is.InRange(200_000_000, 500_000_000), "beat 0 sounds roughly a lead-in from now");
        }

        private static void run(TimeSpan duration)
        {
            using var metronome = Metronome.Create();
            metronome.Volume = 0;
            metronome.Start(120, TimeSpan.FromMilliseconds(200));

            Thread.Sleep(duration);
            var stats = metronome.Stats;
            TestContext.Out.WriteLine($"{duration}: {stats}; drift {(stats.MeasuredSampleRate / stats.SampleRate - 1) * 1e6:0.0} ppm");

            Assert.That(stats.Lost, Is.False);
            Assert.That(stats.WorstErrorNanos, Is.LessThan(1_000_000), "the mapping never predicted a position more than 1 ms off");
            Assert.That(stats.Rejected, Is.LessThan(stats.Observations / 100), "under 1% outliers");
            Assert.That(stats.MeasuredSampleRate / stats.SampleRate, Is.EqualTo(1).Within(0.001), "device clock within 0.1% of nominal");
        }

        private static void waitUntilReady(Metronome metronome)
        {
            long deadline = Clock.Now + 5_000_000_000;
            while (!metronome.IsReady && Clock.Now < deadline)
                Thread.Sleep(10);

            Assert.That(metronome.IsReady, Is.True);
            Thread.Sleep(1000); // let the fit span some frames so the rate is measured
        }
    }
}
