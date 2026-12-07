using System;
using NUnit.Framework;
using Offbeat.Core.Audio;

namespace Offbeat.Core.Tests.Audio
{
    [TestFixture]
    public class AudioClockFitTest
    {
        private const int rate = 48000;

        /// <summary>
        /// A device whose clock runs <paramref name="ppm"/> fast relative to QPC, observed every 2 ms with
        /// ±<paramref name="jitterNanos"/> uniform jitter.
        /// </summary>
        private static (long Time, long Frame) observe(long t, double ppm, long jitterNanos, Random random, long t0 = 1_000_000_000_000)
        {
            double actualRate = rate * (1 + ppm / 1e6);
            long frame = (long)((t - t0) * actualRate / 1e9);
            long jitter = jitterNanos == 0 ? 0 : random.NextInt64(-jitterNanos, jitterNanos + 1);
            return (t + jitter, frame);
        }

        [TestCase(0)]
        [TestCase(100)]
        [TestCase(-300)]
        public void TestTracksDriftOverFiveMinutes(double ppm)
        {
            var random = new Random(1);
            var fit = new AudioClockFit(rate);
            const long t0 = 1_000_000_000_000;
            long worst = 0;

            // 5 minutes of observations every 2 ms with ±0.4 ms jitter (as measured on real hardware).
            for (long t = t0; t < t0 + 300_000_000_000; t += 2_000_000)
            {
                var (time, frame) = observe(t, ppm, 400_000, random);

                if (fit.IsReady && t > t0 + 4_000_000_000)
                {
                    // True time of this frame, without jitter.
                    long truth = t0 + (long)(frame * 1e9 / (rate * (1 + ppm / 1e6)));
                    worst = Math.Max(worst, Math.Abs(fit.TimeOfFrame(frame) - truth));
                }

                fit.Add(time, frame);
            }

            TestContext.Out.WriteLine($"{ppm} ppm: worst error {worst / 1e6:0.000} ms, measured rate {fit.MeasuredSampleRate:0.000}");
            Assert.That(worst, Is.LessThan(1_000_000), "mapping stays within 1 ms of the truth");
            Assert.That(fit.MeasuredSampleRate, Is.EqualTo(rate * (1 + ppm / 1e6)).Within(0.5));
        }

        /// <summary>Feeds <paramref name="n"/> clean observations at the nominal rate, every 2 ms.</summary>
        private static void feed(AudioClockFit fit, int n, long t0 = 0, long f0 = 0)
        {
            for (int i = 0; i < n; i++)
                fit.Add(t0 + i * 2_000_000L, f0 + i * 96L);
        }

        [Test]
        public void TestNotReadyUntilHalfASecond()
        {
            var fit = new AudioClockFit(rate);
            feed(fit, 1000); // 2.0 s minus one step
            Assert.That(fit.IsReady, Is.False);
            Assert.That(fit.MeasuredSampleRate, Is.EqualTo(rate), "too short to measure the rate: nominal");

            feed(fit, 10, t0: 2_000_000_000, f0: 1000 * 96);
            Assert.That(fit.IsReady, Is.True);
        }

        [Test]
        public void TestStalledPositionIsIgnored()
        {
            var fit = new AudioClockFit(rate);
            Assert.That(fit.Add(0, 0), Is.True);
            Assert.That(fit.Add(2_000_000, 0), Is.False, "position hasn't moved (stream starting)");
            Assert.That(fit.Add(4_000_000, 192), Is.True);
        }

        [Test]
        public void TestRejectsOutliers()
        {
            var fit = new AudioClockFit(rate);
            feed(fit, 1100);

            Assert.That(fit.IsReady, Is.True);
            Assert.That(fit.Add(1100 * 2_000_000L + 10_000_000, 1100 * 96), Is.False, "10 ms off");
            Assert.That(fit.Rejected, Is.EqualTo(1));
            Assert.That(fit.TimeOfFrame(1100 * 96), Is.EqualTo(2_200_000_000).Within(1000));
        }

        [Test]
        public void TestRefitsAfterTheMappingChanges()
        {
            // An underrun: playback resumes 20 ms later than the old mapping predicts, for good.
            var fit = new AudioClockFit(rate);
            feed(fit, 1100);
            feed(fit, 300, t0: 1100 * 2_000_000L + 20_000_000, f0: 1100 * 96);

            Assert.That(fit.Resets, Is.EqualTo(1));
            Assert.That(fit.Rejected, Is.EqualTo(AudioClockFit.RESET_AFTER_REJECTIONS));
            Assert.That(fit.TimeOfFrame(1399 * 96), Is.EqualTo(1399 * 2_000_000L + 20_000_000).Within(1000), "follows the new mapping");
        }

        [Test]
        public void TestBackwardsJumpStartsOver()
        {
            // The stream was re-initialised: positions start again from zero.
            var fit = new AudioClockFit(rate);
            feed(fit, 1100);
            feed(fit, 1100, t0: 5_000_000_000, f0: 0);

            Assert.That(fit.Resets, Is.EqualTo(1));
            Assert.That(fit.IsReady, Is.True);
            Assert.That(fit.TimeOfFrame(1099 * 96), Is.EqualTo(5_000_000_000 + 1099 * 2_000_000L).Within(1000), "follows the new mapping");
        }

        [Test]
        public void TestSmallBackwardsStepIsIgnored()
        {
            var fit = new AudioClockFit(rate);
            feed(fit, 1100);
            Assert.That(fit.Add(2_200_000_000, 1099 * 96 - 10), Is.False);
            Assert.That(fit.Resets, Is.Zero);
        }

        [Test]
        public void TestResetClearsMapping()
        {
            var fit = new AudioClockFit(rate);
            feed(fit, 1100, t0: 9_000_000_000);
            fit.Reset();
            Assert.That(fit.TimeOfFrame(0), Is.Zero, "no stale intercept survives a reset");
        }

        [Test]
        public void TestRejectsImplausibleRate()
        {
            var fit = new AudioClockFit(rate);
            // Frames advancing at twice the nominal rate: bad data, keep nominal.
            for (int i = 0; i < 100; i++)
                fit.Add(i * 2_000_000L, i * 192L);

            Assert.That(fit.MeasuredSampleRate, Is.EqualTo(rate));
        }

        [Test]
        public void TestFrameAtInvertsTimeOfFrame()
        {
            var fit = new AudioClockFit(rate);
            for (int i = 0; i < 1000; i++)
                fit.Add(5_000_000_000 + i * 2_000_000L, 1_000_000 + i * 96L);

            long t = fit.TimeOfFrame(1_050_000);
            Assert.That(fit.FrameAt(t), Is.EqualTo(1_050_000).Within(0.01));
        }

        [Test]
        public void TestResetForgets()
        {
            var fit = new AudioClockFit(rate);
            feed(fit, 1100);

            fit.Reset();
            Assert.That(fit.IsReady, Is.False);
            Assert.That(fit.Add(999_000_000_000, 5), Is.True, "after a reset, a wildly different mapping is accepted");
        }

        [Test]
        public void TestLongStreamsKeepPrecision()
        {
            // 30 days into a 48 kHz stream with QPC near a year of uptime: values large enough to lose precision as doubles.
            var fit = new AudioClockFit(rate);
            const long t0 = 31_536_000_000_000_000;
            const long f0 = 30L * 24 * 3600 * rate;

            for (int i = 0; i < 2000; i++)
                fit.Add(t0 + i * 2_000_000L, f0 + i * 96L);

            Assert.That(fit.TimeOfFrame(f0 + 2000 * 96L), Is.EqualTo(t0 + 4_000_000_000).Within(100));
        }
    }
}
