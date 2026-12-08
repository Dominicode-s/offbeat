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
            tracker.Prime();
            Assert.That(tracker.TakeNew(), Is.Empty, "already there when the screen first opened");

            runs.Save(RunStoreTest.Played(new StreamDrill { Bpm = 200, Notes = 64 }), null);
            Assert.That(tracker.TakeNew().Select(e => e.Achievement.Id), Is.EquivalentTo(new[] { "stream-180", "stream-200" }));
            Assert.That(tracker.TakeNew(), Is.Empty, "only once");
        }

        [Test]
        public void TestFirstEverRunIsAnnounced()
        {
            // As the app does it: primed when the screen opens, then the run saved, then asked.
            tracker.Prime();
            runs.Save(RunStoreTest.Played(new StreamDrill { Bpm = 120, Notes = 32 }), null);
            Assert.That(tracker.TakeNew().Single().Achievement.Id, Is.EqualTo("first-drill"));
        }

        [Test]
        public void TestPlansThatWerentFinishedDontCount()
        {
            // Five of ten sessions done, then the plan's cut to five: its old session 5 isn't its new last.
            var plan = plans.Save(PlanStoreTest.Small(sessions: 10));
            for (int i = 0; i < 5; i++)
                plans.RecordSession(plan.Key, i, 0, 0);
            plans.Save(PlanStoreTest.Small(sessions: 5), plan.Id);
            plans.Restart(plan.Key);

            // A deleted plan's progress, then a shorter plan in the same row.
            var other = plans.Save(PlanStoreTest.Small("Other", sessions: 6));
            plans.RecordSession(other.Key, 0, 0, 0);
            plans.RecordSession(other.Key, 1, 0, 0);
            plans.Delete(other);
            plans.Save(PlanStoreTest.Small("Third", sessions: 2));

            Assert.That(plans.PlansFinishedAt(), Is.Empty);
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
