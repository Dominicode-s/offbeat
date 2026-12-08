using System;
using NUnit.Framework;
using Offbeat.Core.Scoring;

namespace Offbeat.Core.Tests.Scoring
{
    [TestFixture]
    public class OffsetTestSessionTest
    {
        private const long ms = 1_000_000;

        /// <summary>Taps every beat with the given error pattern; returns how many taps it took to complete.</summary>
        private static int tapUntilComplete(OffsetTestSession session, Func<int, long> errorOf, int maxBeats = 1000)
        {
            long interval = (long)session.BeatIntervalNanos;

            for (int beat = 0; beat < maxBeats; beat++)
            {
                long beatTime = 1_000_000_000L + beat * interval;
                session.Add(beatTime + errorOf(beat), beat, beatTime);

                if (session.IsComplete)
                    return beat + 1;
            }

            return -1;
        }

        [Test]
        public void TestConsistentPlayerStopsAtMinimum()
        {
            var session = new OffsetTestSession(OffsetTestMode.Audio, 120);
            int taps = tapUntilComplete(session, b => 15 * ms + (b % 3 - 1) * ms);

            Assert.That(taps, Is.EqualTo(OffsetTestRules.DEFAULT.WarmUpTaps + OffsetTestRules.DEFAULT.MinTaps));
            Assert.That(session.Analysis.Stats.MeanNanos, Is.EqualTo(15 * ms).Within(ms));
            Assert.That(session.Progress, Is.EqualTo(1));
        }

        [Test]
        public void TestNoisyPlayerRunsToTheCap()
        {
            var random = new Random(3);
            var session = new OffsetTestSession(OffsetTestMode.Combined, 150);
            int taps = tapUntilComplete(session, _ => (long)((random.NextDouble() - 0.5) * 120 * ms));

            Assert.That(taps, Is.EqualTo(OffsetTestRules.DEFAULT.WarmUpTaps + OffsetTestRules.DEFAULT.MaxTaps));
        }

        [Test]
        public void TestNoTapsAfterCompletion()
        {
            var session = new OffsetTestSession(OffsetTestMode.Audio, 120);
            tapUntilComplete(session, _ => 0);
            int counted = session.Counted;

            Assert.That(session.Add(999_000_000_000, 9999, 999_000_000_000), Is.False);
            Assert.That(session.Counted, Is.EqualTo(counted));
        }

        [Test]
        public void TestProgressNeverHintsAtDirection()
        {
            // Same spread, opposite bias: identical progress.
            var early = new OffsetTestSession(OffsetTestMode.Audio, 120);
            var late = new OffsetTestSession(OffsetTestMode.Audio, 120);

            for (int beat = 0; beat < 30; beat++)
            {
                long beatTime = 1_000_000_000L + beat * 500 * ms;
                long jitter = (beat % 5 - 2) * 4 * ms;
                early.Add(beatTime - 20 * ms + jitter, beat, beatTime);
                late.Add(beatTime + 20 * ms + jitter, beat, beatTime);
            }

            Assert.That(early.Progress, Is.EqualTo(late.Progress));
            Assert.That(early.Progress, Is.InRange(0.01, 0.99));
        }

        [TestCase(OffsetTestMode.Audio, 59)]
        [TestCase(OffsetTestMode.Audio, 121)]
        [TestCase(OffsetTestMode.Visual, 89)]
        [TestCase(OffsetTestMode.Combined, 89)]
        [TestCase(OffsetTestMode.Visual, 201)]
        [TestCase(OffsetTestMode.Combined, 201)]
        [TestCase(OffsetTestMode.Audio, double.NaN)]
        public void TestTempoRange(OffsetTestMode mode, double bpm)
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => _ = new OffsetTestSession(mode, bpm));
        }

        [TestCase(OffsetTestMode.Audio, 120)]
        [TestCase(OffsetTestMode.Visual, 200)]
        [TestCase(OffsetTestMode.Combined, 200)]
        public void TestFastestTempoAllowed(OffsetTestMode mode, double bpm)
        {
            Assert.That(OffsetTestSession.MaxBpmFor(mode), Is.EqualTo(bpm));
            Assert.DoesNotThrow(() => _ = new OffsetTestSession(mode, bpm));
        }

        [TestCase(OffsetTestMode.Audio, 60)]
        [TestCase(OffsetTestMode.Visual, 90)]
        [TestCase(OffsetTestMode.Combined, 90)]
        public void TestSlowestTempoAllowed(OffsetTestMode mode, double bpm)
        {
            Assert.That(OffsetTestSession.MinBpmFor(mode), Is.EqualTo(bpm));
            Assert.DoesNotThrow(() => _ = new OffsetTestSession(mode, bpm));
        }

        [Test]
        public void TestWirelessDelayIsUsableAtTheSlowestAudioTempo()
        {
            const double ms = 1e6;
            double beat = 60e9 / OffsetTestSession.AUDIO_MIN_BPM;
            Assert.That(OffsetRecommendation.IsReliable(250 * ms, beat), Is.True, "a typical Bluetooth delay");
            Assert.That(OffsetRecommendation.IsReliable(284 * ms, beat), Is.True);
            Assert.That(OffsetRecommendation.IsReliable(286 * ms, beat), Is.False, "beyond osu!'s 300 ms limit after the platform offset");
            Assert.That(OffsetRecommendation.IsReliable(250 * ms, 60e9 / OffsetTestSession.AUDIO_MAX_BPM), Is.False);
        }

        [Test]
        public void TestProgressNeverGoesBackwards()
        {
            // Steady taps with a stray every 17 beats: the underlying estimate dips after each stray, the bar must not.
            var random = new Random(4);
            var session = new OffsetTestSession(OffsetTestMode.Audio, 120);
            double last = 0;

            for (int beat = 0; beat < 300 && !session.IsComplete; beat++)
            {
                long beatTime = 1_000_000_000L + beat * 500 * ms;
                double z = Math.Sqrt(-2 * Math.Log(1 - random.NextDouble())) * Math.Sin(2 * Math.PI * random.NextDouble());
                long error = beat % 17 == 0 ? 45 * ms : (long)(z * 8 * ms);
                session.Add(beatTime + error, beat, beatTime);

                Assert.That(session.Progress, Is.GreaterThanOrEqualTo(last), $"after beat {beat}");
                last = session.Progress;
            }
        }
    }
}
