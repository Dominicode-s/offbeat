using NUnit.Framework;
using Offbeat.Game.Drills;

namespace Offbeat.Game.Tests.Drills
{
    [TestFixture]
    public class DrillFeedbackTest
    {
        private const double beat = 500_000_000; // 120 BPM

        [TestCase(-2_000_000_000L, 4)]
        [TestCase(-1_600_000_000L, 4)]
        [TestCase(-1_500_000_000L, 3)]
        [TestCase(-600_000_000L, 2)]
        [TestCase(-1L, 1)]
        public void TestCountIn(long now, int expected) => Assert.That(DrillFeedback.CountInBeat(now, beat), Is.EqualTo(expected));

        [Test]
        public void TestNoCountInOutsideIt()
        {
            Assert.That(DrillFeedback.CountInBeat(0, beat), Is.Null, "the notes have started");
            Assert.That(DrillFeedback.CountInBeat(-2_100_000_000L, beat), Is.Null, "the lead-in before the first click");
        }

        [Test]
        public void TestProgress()
        {
            Assert.That(DrillFeedback.Progress(-100, 1000), Is.Zero);
            Assert.That(DrillFeedback.Progress(250, 1000), Is.EqualTo(0.25f));
            Assert.That(DrillFeedback.Progress(5000, 1000), Is.EqualTo(1));
            Assert.That(DrillFeedback.Progress(0, 0), Is.EqualTo(1));
        }

        [TestCase(null, "")]
        [TestCase(2.9, "On time")]
        [TestCase(-2.9, "On time")]
        [TestCase(6.4, "6 ms late")]
        [TestCase(-4.0, "4 ms early")]
        public void TestDescribeDrift(double? meanMs, string expected) => Assert.That(DrillFeedback.DescribeDrift(meanMs), Is.EqualTo(expected));

        [Test]
        public void TestDriftFollowsTheLastTaps()
        {
            var drift = new RecentDrift();
            Assert.That(drift.MeanMs, Is.Null);

            for (int i = 0; i < DrillFeedback.DRIFT_TAPS; i++)
                drift.Add(10_000_000);
            Assert.That(drift.MeanMs, Is.EqualTo(10).Within(1e-9));

            // A run of early taps pushes the late ones out entirely.
            for (int i = 0; i < DrillFeedback.DRIFT_TAPS; i++)
                drift.Add(-4_000_000);
            Assert.That(drift.MeanMs, Is.EqualTo(-4).Within(1e-9));

            drift.Clear();
            Assert.That(drift.MeanMs, Is.Null);
        }
    }
}
