using System.Linq;
using NUnit.Framework;
using Offbeat.Core.Drills;

namespace Offbeat.Core.Tests.Drills
{
    [TestFixture]
    public class GhostTest
    {
        private const long ms = 1_000_000;

        private static DrillRun played(DrillSpec spec, int missEvery = 0)
        {
            var chart = spec.Generate();
            var windows = new HitWindows(8);
            var taps = chart.Notes.Where(n => missEvery == 0 || n.Index % missEvery != 0).Select(n => new DrillTap(n.TimeNanos + 5 * ms, (TapKey)(n.Index % 2)));
            return new DrillRun(spec, 8, new[] { new DrillSetRun(0, chart, DrillJudge.Replay(chart, windows, taps)) }, true);
        }

        [Test]
        public void TestFollowsTheRunAsTimeGoesOn()
        {
            var spec = new StreamDrill { Bpm = 120, Notes = 32 }; // a note every 125 ms
            var ghost = new Ghost(played(spec), "Your best");

            Assert.That(ghost.At(0, -1000 * ms)!.Value.Great, Is.Zero, "before the start");
            int tappedBy1s = spec.Generate().Notes.Count(n => n.TimeNanos + 5 * ms <= 1000 * ms);
            Assert.That(tappedBy1s, Is.InRange(2, 31));
            Assert.That(ghost.At(0, 1000 * ms)!.Value.Great, Is.EqualTo(tappedBy1s), "the notes tapped by then");
            var end = ghost.At(0, 10_000 * ms)!.Value;
            Assert.That((end.Great, end.Miss, end.Accuracy), Is.EqualTo((32, 0, 1.0)));
        }

        [Test]
        public void TestMissesShowWhenTheirWindowPasses()
        {
            var ghost = new Ghost(played(new StreamDrill { Bpm = 120, Notes = 32 }, missEvery: 4), "Your best");
            var stats = ghost.At(0, 10_000 * ms)!.Value;
            Assert.That((stats.Great, stats.Miss), Is.EqualTo((24, 8)));
            Assert.That(stats.Accuracy, Is.EqualTo(ghost.Final(0)!.Value.Accuracy));
        }

        [Test]
        public void TestGoingBackStartsAgain()
        {
            var spec = new StreamDrill { Bpm = 120, Notes = 32 };
            var ghost = new Ghost(played(spec), "x");
            ghost.At(0, 10_000 * ms);
            Assert.That(ghost.At(0, 1000 * ms)!.Value.Great, Is.EqualTo(spec.Generate().Notes.Count(n => n.TimeNanos + 5 * ms <= 1000 * ms)));
        }

        [Test]
        public void TestSetsItNeverReached()
        {
            var ghost = new Ghost(played(new StreamDrill { Bpm = 120, Notes = 32 }), "x");
            Assert.That(ghost.At(1, 0), Is.Null);
            Assert.That(ghost.Final(1), Is.Null);
            Assert.That(ghost.At(-1, 0), Is.Null);
        }
    }
}
