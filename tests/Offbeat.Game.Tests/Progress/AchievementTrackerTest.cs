using System;
using System.Linq;
using NUnit.Framework;
using Offbeat.Core.Drills;
using Offbeat.Core.Training;
using Offbeat.Game.Progress;
using Offbeat.Game.Store;
using Offbeat.Game.Tests.Store;

namespace Offbeat.Game.Tests.Progress
{
    [TestFixture]
    public sealed class AchievementTrackerTest : IDisposable
    {
        private TempDatabase temp = null!;
        private RunStore runs = null!;
        private PlanStore plans = null!;
        private AchievementTracker tracker = null!;

        [SetUp]
        public void SetUp()
        {
            temp = new TempDatabase();
            runs = new RunStore(temp.Database);
            plans = new PlanStore(temp.Database);
            tracker = new AchievementTracker(temp.Database, runs, new ProfileStore(temp.Database), plans);
        }

        [TearDown]
        public void Dispose() => temp?.Dispose();

        [Test]
        public void TestExistingHistoryIsntAFlood()
        {
            runs.Save(RunStoreTest.Played(new StreamDrill { Bpm = 120, Notes = 32 }), null);
            Assert.That(tracker.Earned().Select(e => e.Achievement.Id), Does.Contain("first-drill"));
            Assert.That(tracker.TakeNew(), Is.Empty, "already there the first time it's asked");

            runs.Save(RunStoreTest.Played(new StreamDrill { Bpm = 200, Notes = 64 }), null);
            Assert.That(tracker.TakeNew().Select(e => e.Achievement.Id), Is.EquivalentTo(new[] { "stream-180", "stream-200" }));
            Assert.That(tracker.TakeNew(), Is.Empty, "only once");
        }

        [Test]
        public void TestFirstEverRunIsAnnounced()
        {
            Assert.That(tracker.TakeNew(), Is.Empty);
            runs.Save(RunStoreTest.Played(new StreamDrill { Bpm = 120, Notes = 32 }), null);
            Assert.That(tracker.TakeNew().Single().Achievement.Id, Is.EqualTo("first-drill"));
        }

        [Test]
        public void TestFinishingAPlan()
        {
            var plan = plans.Save(PlanStoreTest.Small(sessions: 2));
            plans.RecordSession(plan.Key, 0, 0, 0);
            Assert.That(plans.PlansFinishedAt(), Is.Empty);
            plans.RecordSession(plan.Key, 1, 0, 0);
            plans.Restart(plan.Key);
            Assert.That(plans.PlansFinishedAt(), Has.Count.EqualTo(1), "still counts after starting again");
            Assert.That(tracker.Earned().Select(e => e.Achievement.Id), Does.Contain("plan"));
        }
    }
}
