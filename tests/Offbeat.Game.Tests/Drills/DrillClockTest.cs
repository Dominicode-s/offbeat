using NUnit.Framework;
using Offbeat.Game.Drills;

namespace Offbeat.Game.Tests.Drills
{
    [TestFixture]
    public class DrillClockTest
    {
        private bool ready;
        private long origin;

        private DrillClock clock() => new DrillClock((out long o) =>
        {
            o = origin;
            return ready;
        });

        [Test]
        public void TestNothingBeforeTheClockIsReady()
        {
            Assert.That(clock().TryGetTapTime(1000, out _), Is.False);
        }

        [Test]
        public void TestKeepsTheLastOriginWhileTheClockRelocks()
        {
            var c = clock();
            ready = true;
            origin = 5_000;
            Assert.That(c.TryGetTapTime(6_000, out long first), Is.True);
            Assert.That(first, Is.EqualTo(1_000));

            ready = false; // e.g. re-locking after an underrun
            Assert.That(c.TryGetTapTime(7_000, out long during), Is.True, "the tap isn't dropped");
            Assert.That(during, Is.EqualTo(2_000));
        }

        [Test]
        public void TestTapsNeverGoBackwards()
        {
            var c = clock();
            ready = true;
            origin = 5_000;
            c.TryGetTapTime(6_000, out _);

            origin = 5_400; // the fit moved the origin later
            Assert.That(c.TryGetTapTime(6_100, out long t), Is.True);
            Assert.That(t, Is.EqualTo(1_000), "held at the previous tap, not 700");
            Assert.That(c.TryGetChartTime(6_100, out long raw) && raw == 700, "plain chart time isn't clamped");
        }

        [Test]
        public void TestOffsetMovesChartTimeBack()
        {
            // A player measured 20 ns late is judged as if each tap were 20 ns earlier.
            var c = new DrillClock((out long o) =>
            {
                o = 5_000;
                return true;
            }, offsetNanos: 20);

            Assert.That(c.TryGetTapTime(6_000, out long t) && t == 980);
        }
    }
}
