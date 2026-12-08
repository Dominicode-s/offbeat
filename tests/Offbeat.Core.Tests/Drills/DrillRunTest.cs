using NUnit.Framework;
using Offbeat.Core.Drills;

namespace Offbeat.Core.Tests.Drills
{
    [TestFixture]
    public class DrillRunTest
    {
        private static readonly BpmLadderDrill ladder = new BpmLadderDrill { StartBpm = 150, StepBpm = 10, NotesPerSet = 64, MaxUnstableRate = 120, MaxSets = 3 };

        private static DrillStats stats(int hits, int misses, double ur) => new DrillStats(hits, 0, 0, misses, 0, 0, 1, 0, ur, 0, 0, hits);

        [Test]
        public void TestLadderClimbsWhileSteady()
        {
            Assert.That(DrillRun.LadderContinues(ladder, 0, stats(64, 0, 100)), Is.True);
            Assert.That(DrillRun.LadderContinues(ladder, 0, stats(64, 0, 121)), Is.False, "UR over the limit");
            Assert.That(DrillRun.LadderContinues(ladder, 2, stats(64, 0, 80)), Is.False, "no more sets");
        }

        [Test]
        public void TestLadderStopsWhenThePlayerDoes()
        {
            // A handful of hits can have a tiny UR: missing most of the set ends the ladder anyway.
            Assert.That(DrillRun.LadderContinues(ladder, 0, stats(3, 61, 20)), Is.False);
            Assert.That(DrillRun.LadderContinues(ladder, 0, stats(58, 6, 100)), Is.True, "a tenth missed is fine");
            Assert.That(DrillRun.LadderContinues(ladder, 0, stats(57, 7, 100)), Is.False);
            Assert.That(DrillRun.LadderContinues(ladder, 0, stats(0, 0, 0)), Is.False);
        }

        [Test]
        public void TestMetronomeTempo()
        {
            Assert.That(DrillRun.MetronomeBpm(new StreamDrill { Bpm = 222 }, 0), Is.EqualTo(222));
            Assert.That(DrillRun.MetronomeBpm(new DeathstreamDrill { StartBpm = 170, EndBpm = 200 }, 0), Is.EqualTo(170));
            Assert.That(DrillRun.MetronomeBpm(ladder, 2), Is.EqualTo(170));
            Assert.That(DrillRun.Ramps(new DeathstreamDrill { StartBpm = 170, EndBpm = 200 }), Is.True);
            Assert.That(DrillRun.Ramps(new DeathstreamDrill { StartBpm = 170, EndBpm = 170 }), Is.False);
            Assert.That(DrillRun.Ramps(new StreamDrill()), Is.False);
        }
    }
}
