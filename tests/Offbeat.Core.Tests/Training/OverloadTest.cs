using System.Linq;
using NUnit.Framework;
using Offbeat.Core.Drills;
using Offbeat.Core.Training;

namespace Offbeat.Core.Tests.Training
{
    [TestFixture]
    public class OverloadTest
    {
        private static int adjust(params (int, int)[] sessions) => Overload.Adjustment(sessions);

        [Test]
        public void TestNothingDone() => Assert.That(adjust(), Is.Zero);

        [Test]
        public void TestEachMetSessionRaisesIt() => Assert.That(adjust((1, 1), (2, 2), (3, 3)), Is.EqualTo(15));

        [Test]
        public void TestOneMissHoldsIt() => Assert.That(adjust((1, 1), (0, 1)), Is.EqualTo(5));

        [Test]
        public void TestTwoMissesInARowLowerIt() => Assert.That(adjust((1, 1), (0, 1), (1, 2)), Is.Zero);

        [Test]
        public void TestAMetSessionResetsTheMisses() => Assert.That(adjust((0, 1), (1, 1), (0, 1)), Is.EqualTo(5));

        [Test]
        public void TestSessionsWithoutTargetsDontCount() => Assert.That(adjust((0, 1), (0, 0), (0, 1)), Is.EqualTo(-5));

        [Test]
        public void TestLimited()
        {
            Assert.That(adjust(Enumerable.Repeat((1, 1), 20).ToArray()), Is.EqualTo(Overload.MAX_BPM));
            Assert.That(adjust(Enumerable.Repeat((0, 1), 40).ToArray()), Is.EqualTo(-Overload.MAX_BPM));
            Assert.That(adjust(Enumerable.Repeat((1, 1), 20).Append((0, 1)).Append((0, 1)).ToArray()), Is.EqualTo(Overload.MAX_BPM - Overload.STEP_BPM));
        }

        [Test]
        public void TestShiftingDrills()
        {
            Assert.That(Overload.Shift(new StreamDrill { Bpm = 180 }, 10), Is.EqualTo(new StreamDrill { Bpm = 190 }));
            Assert.That(Overload.Shift(new DeathstreamDrill { StartBpm = 170, EndBpm = 190 }, -10), Is.EqualTo(new DeathstreamDrill { StartBpm = 160, EndBpm = 180 }));
            Assert.That(Overload.Shift(new GallopDrill { Bpm = 395 }, 10), Is.EqualTo(new GallopDrill { Bpm = DrillSpec.MAX_BPM }));
            Assert.That(Overload.Shift(new SingleTapDrill { Bpm = 65 }, -10), Is.EqualTo(new SingleTapDrill { Bpm = DrillSpec.MIN_BPM }));

            var ladder = new BpmLadderDrill();
            var speed = new SpeedTestDrill { Seconds = 10 };
            Assert.That(Overload.Shift(ladder, 10), Is.SameAs(ladder));
            Assert.That(Overload.Shift(speed, 10), Is.SameAs(speed));
        }

        [Test]
        public void TestShiftsGoAsFarAsTheyValidlyCan()
        {
            // 100 BPM for 600 s is 4000 notes, near the 4096 limit: 102 BPM is as fast as it gets.
            var longest = new DeathstreamDrill { StartBpm = 100, EndBpm = 100, Seconds = 600 };
            Assert.That(Overload.Shift(longest, 40), Is.EqualTo(longest with { StartBpm = 102, EndBpm = 102 }));

            // Rhythm drills stop at 300 BPM: never slower than written after a met session.
            var rhythm = new RhythmDrill { Bpm = 290 };
            Assert.DoesNotThrow(rhythm.Validate);
            Assert.That(Overload.Shift(rhythm, 15), Is.EqualTo(rhythm with { Bpm = 300 }));

            Assert.That(Overload.Shift(new BurstDrill { Bpm = 200 }, -5), Is.EqualTo(new BurstDrill { Bpm = 195 }));
            Assert.That(Overload.Shift(new AlternateCheckDrill { Bpm = 160 }, 5), Is.EqualTo(new AlternateCheckDrill { Bpm = 165 }));
        }

        [Test]
        public void TestWhatCanShift()
        {
            Assert.That(Overload.CanShift(new StreamDrill()), Is.True);
            Assert.That(Overload.CanShift(new BpmLadderDrill()), Is.False);
            Assert.That(Overload.CanShift(new SpeedTestDrill { Seconds = 10 }), Is.False);
        }

        [Test]
        public void TestShiftingASession()
        {
            var session = new PlanSession("A", new[] { new PlanItem(new StreamDrill { Bpm = 180 }, 2, new PlanTarget(120, null)) });
            var shifted = Overload.Shift(session, 5);
            Assert.That(shifted.Items.Single(), Is.EqualTo(new PlanItem(new StreamDrill { Bpm = 185 }, 2, new PlanTarget(120, null))));
            Assert.That(Overload.Shift(session, 0), Is.SameAs(session));
        }
    }
}
