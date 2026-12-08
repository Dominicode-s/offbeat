using System;
using System.Linq;
using NUnit.Framework;
using Offbeat.Core.Drills;
using Offbeat.Core.Training;
using Offbeat.Game.Store;

namespace Offbeat.Game.Tests.Store
{
    [TestFixture]
    public sealed class PlanStoreTest : IDisposable
    {
        private TempDatabase temp = null!;
        private PlanStore plans = null!;

        [SetUp]
        public void SetUp()
        {
            temp = new TempDatabase();
            plans = new PlanStore(temp.Database);
        }

        [TearDown]
        public void Dispose() => temp?.Dispose();

        public static TrainingPlan Small(string name = "Mine", int sessions = 2) => new TrainingPlan(name, "A small plan.",
            Enumerable.Range(1, sessions).Select(i => new PlanSession($"Day {i}", new[]
            {
                new PlanItem(new StreamDrill { Bpm = 150, Notes = 32 }, 1, new PlanTarget(150, null)),
            })).ToArray());

        [Test]
        public void TestStartersComeFirstThenOwnByName()
        {
            var b = plans.Save(Small("b plan"));
            var a = plans.Save(Small("A plan"));

            var all = plans.All();
            Assert.That(all.Take(StarterPlans.ALL.Count).All(p => p.IsStarter), Is.True);
            Assert.That(all.Skip(StarterPlans.ALL.Count).Select(p => p.Key), Is.EqualTo(new[] { a.Key, b.Key }));
            Assert.That(plans.Find(a.Key)!.Plan, Is.EqualTo(Small("A plan")));
            Assert.That(plans.Find("starter:" + StarterPlans.ALL[0].Name)!.Plan, Is.SameAs(StarterPlans.ALL[0]));
        }

        [Test]
        public void TestSavingChecksNames()
        {
            plans.Save(Small());

            Assert.That(Assert.Throws<ArgumentException>(() => plans.Save(Small("MINE")))!.Message, Does.Contain("already a plan"));
            Assert.That(Assert.Throws<ArgumentException>(() => plans.Save(Small(StarterPlans.ALL[0].Name.ToUpperInvariant())))!.Message, Does.Contain("starter plan"));
            Assert.Throws<ArgumentException>(() => plans.Save(Small(" ")));
            Assert.Throws<ArgumentException>(() => plans.Save(Small(), id: 999));
        }

        [Test]
        public void TestReplacingKeepsProgress()
        {
            var saved = plans.Save(Small());
            plans.RecordSession(saved.Key, 0, 1, 1);

            var changed = plans.Save(Small("Renamed", sessions: 3), saved.Id);

            Assert.That(changed.Key, Is.EqualTo(saved.Key));
            Assert.That(plans.Find(saved.Key)!.Plan.Name, Is.EqualTo("Renamed"));
            Assert.That(plans.NextSession(saved.Key), Is.EqualTo(1));
        }

        [Test]
        public void TestProgressAndRestart()
        {
            const string key = "starter:Speed ramp";
            Assert.That(plans.NextSession(key), Is.Zero);

            plans.RecordSession(key, 0, 2, 3);
            plans.RecordSession(key, 1, 0, 0);
            Assert.That(plans.NextSession(key), Is.EqualTo(2));
            Assert.That(plans.Done(key).Select(d => (d.SessionIndex, d.TargetsMet, d.Targets)), Is.EqualTo(new[] { (0, 2, 3), (1, 0, 0) }));

            plans.Restart(key);
            Assert.That(plans.NextSession(key), Is.Zero);
            Assert.That(plans.Done(key), Is.Empty);
        }

        [Test]
        public void TestFollowingAndDeleting()
        {
            Assert.That(plans.Active, Is.Null);

            var saved = plans.Save(Small());
            plans.ActiveKey = saved.Key;
            plans.RecordSession(saved.Key, 0, 1, 1);
            Assert.That(plans.Active, Is.EqualTo(saved));

            plans.Delete(saved);
            Assert.That(plans.Active, Is.Null);
            Assert.That(plans.All().Any(p => p.Key == saved.Key), Is.False);

            // A new plan can get the same row id: it starts from the beginning, not where the deleted one was.
            var again = plans.Save(Small("Another"));
            Assert.That(again.Key, Is.EqualTo(saved.Key));
            Assert.That(plans.NextSession(again.Key), Is.Zero);
        }

        [Test]
        public void TestTempoAdjustment()
        {
            var saved = plans.Save(Small(sessions: 6));
            plans.RecordSession(saved.Key, 0, 1, 1);
            Assert.That(plans.TempoAdjustment(saved.Key), Is.Zero, "off unless chosen");

            System.Threading.Thread.Sleep(2); // a later millisecond than that session
            plans.SetOverloads(saved.Key, true);
            Assert.That(plans.TempoAdjustment(saved.Key), Is.Zero, "sessions from before it was on don't count");

            System.Threading.Thread.Sleep(2); // a later millisecond than turning it on
            plans.RecordSession(saved.Key, 1, 1, 1);
            plans.RecordSession(saved.Key, 2, 1, 1);
            Assert.That(plans.TempoAdjustment(saved.Key), Is.EqualTo(10));

            plans.SetOverloads(saved.Key, true);
            Assert.That(plans.TempoAdjustment(saved.Key), Is.EqualTo(10), "turning it on again while on changes nothing");

            plans.SetOverloads(saved.Key, false);
            Assert.That(plans.TempoAdjustment(saved.Key), Is.Zero);
            plans.SetOverloads(saved.Key, true);
            Assert.That(plans.TempoAdjustment(saved.Key), Is.Zero, "off and on again starts afresh");

            plans.Restart(saved.Key);
            Assert.That(plans.TempoAdjustment(saved.Key), Is.Zero, "starts again with the plan");
            Assert.That(plans.Overloads(saved.Key), Is.True, "but stays chosen");

            plans.Delete(saved);
            var again = plans.Save(Small("Another"));
            Assert.That(again.Key, Is.EqualTo(saved.Key));
            Assert.That(plans.Overloads(again.Key), Is.False, "a new plan in the same row doesn't inherit it");
        }

        [Test]
        public void TestStarterPlansCantBeDeleted()
        {
            var starter = plans.All()[0];
            plans.Delete(starter);
            Assert.That(plans.All()[0], Is.EqualTo(starter));
        }

        [Test]
        public void TestUnreadablePlansAreSkipped()
        {
            plans.Save(Small());
            temp.Database.Use(c =>
            {
                using var command = c.CreateCommand();
                command.CommandText = "UPDATE plans SET plan = '{}'";
                return command.ExecuteNonQuery();
            });

            Assert.That(plans.All(), Has.Count.EqualTo(StarterPlans.ALL.Count));
        }
    }
}
