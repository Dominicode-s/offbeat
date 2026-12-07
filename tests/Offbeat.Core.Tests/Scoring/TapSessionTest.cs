using NUnit.Framework;
using Offbeat.Core.Scoring;

namespace Offbeat.Core.Tests.Scoring
{
    [TestFixture]
    public class TapSessionTest
    {
        private const long ms = 1_000_000;
        private const double interval = 500 * ms; // 120 BPM

        [Test]
        public void TestWarmUpIsDiscarded()
        {
            var session = new TapSession(warmUpTaps: 2);

            Assert.That(session.Add(1000 * ms + 5 * ms, 2, 1000 * ms, interval), Is.Null);
            Assert.That(session.Add(1500 * ms + 5 * ms, 3, 1500 * ms, interval), Is.Null);
            Assert.That(session.WarmUpRemaining, Is.Zero);
            Assert.That(session.Add(2000 * ms + 7 * ms, 4, 2000 * ms, interval), Is.EqualTo(7 * ms));
            Assert.That(session.Errors, Is.EqualTo(new[] { 7 * ms }));
        }

        [Test]
        public void TestEarlyIsNegative()
        {
            var session = new TapSession(0);
            Assert.That(session.Add(990 * ms, 2, 1000 * ms, interval), Is.EqualTo(-10 * ms));
        }

        [Test]
        public void TestTapsFarFromAnyBeatAreIgnored()
        {
            var session = new TapSession(0);
            Assert.That(session.Add(1260 * ms, 2, 1000 * ms, interval), Is.Null, "more than half a beat away");
            Assert.That(session.Errors, Is.Empty);
        }

        [Test]
        public void TestDoubleTapOnOneBeatCountsOnce()
        {
            var session = new TapSession(0);
            Assert.That(session.Add(1002 * ms, 2, 1000 * ms, interval), Is.EqualTo(2 * ms));
            Assert.That(session.Add(1040 * ms, 2, 1000 * ms, interval), Is.Null);
            Assert.That(session.Stats.Count, Is.EqualTo(1));
        }

        [Test]
        public void TestDoubleTapsDontUseUpWarmUp()
        {
            var session = new TapSession(warmUpTaps: 2);

            Assert.That(session.Add(1000 * ms, 2, 1000 * ms, interval), Is.Null, "warm-up 1");
            Assert.That(session.Add(1030 * ms, 2, 1000 * ms, interval), Is.Null, "double tap: ignored");
            Assert.That(session.Add(1060 * ms, 2, 1000 * ms, interval), Is.Null, "triple tap: ignored");
            Assert.That(session.WarmUpRemaining, Is.EqualTo(1), "only one warm-up tap used");
        }

        [Test]
        public void TestDoubleTapOnLastWarmUpBeatIsNotCounted()
        {
            var session = new TapSession(warmUpTaps: 2);
            session.Add(1000 * ms, 2, 1000 * ms, interval);
            session.Add(1500 * ms, 3, 1500 * ms, interval);

            Assert.That(session.Add(1560 * ms, 3, 1500 * ms, interval), Is.Null, "second tap on a warm-up beat");
            Assert.That(session.Errors, Is.Empty);
        }

        [Test]
        public void TestHalfIntervalBoundary()
        {
            var session = new TapSession(0);
            Assert.That(session.Add(1250 * ms, 2, 1000 * ms, interval), Is.EqualTo(250 * ms), "exactly half a beat is kept");
            Assert.That(session.Add(1750 * ms + 1, 3, 1500 * ms, interval), Is.Null, "just over half a beat is not");
        }
    }
}
