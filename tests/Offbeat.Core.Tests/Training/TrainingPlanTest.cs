using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Offbeat.Core.Drills;
using Offbeat.Core.Training;

namespace Offbeat.Core.Tests.Training
{
    [TestFixture]
    public class TrainingPlanTest
    {
        public static IEnumerable<TrainingPlan> Starters() => StarterPlans.ALL;

        [TestCaseSource(nameof(Starters))]
        public void TestStarterPlansAreValid(TrainingPlan plan)
        {
            Assert.DoesNotThrow(plan.Validate);
            foreach (var item in plan.Sessions.SelectMany(s => s.Items))
                Assert.DoesNotThrow(() => item.Drill.Generate(), item.Drill.Describe());
        }

        [TestCaseSource(nameof(Starters))]
        public void TestPlansRoundTrip(TrainingPlan plan)
        {
            Assert.That(PlanJson.Deserialize(PlanJson.Serialize(plan)), Is.EqualTo(plan));
        }

        [Test]
        public void TestStreamStaminaIsFourWeeks()
        {
            var plan = StarterPlans.ALL.Single(p => p.Name.StartsWith("Stream stamina", StringComparison.Ordinal));
            Assert.That(plan.Sessions, Has.Count.EqualTo(12));
            Assert.That(((StreamDrill)plan.Sessions[^1].Items[1].Drill).Bpm, Is.GreaterThan(((StreamDrill)plan.Sessions[0].Items[1].Drill).Bpm), "it gets faster");
        }

        private static DrillSummary run(double accuracy, double ur, bool completed = true) =>
            new DrillSummary(accuracy, ur, 0, 0, 0, 0, 0, 0, 0, 0, 0, completed);

        [Test]
        public void TestTargets()
        {
            var both = new PlanTarget(MaxUnstableRate: 120, MinAccuracy: 0.95);
            Assert.That(both.IsMetBy(run(0.96, 110)), Is.True);
            Assert.That(both.IsMetBy(run(0.94, 110)), Is.False);
            Assert.That(both.IsMetBy(run(0.96, 121)), Is.False);
            Assert.That(both.IsMetBy(run(1, 50, completed: false)), Is.False, "a stopped run never meets a target");
            Assert.That(new PlanTarget().IsMetBy(run(0, 999)), Is.True, "no target: finishing is enough");

            Assert.That(both.Describe(), Is.EqualTo("UR ≤ 120, accuracy ≥ 95%"));
            Assert.That(new PlanTarget(MinAccuracy: 0.975).Describe(), Is.EqualTo("accuracy ≥ 97.5%"));
        }

        [Test]
        public void TestInvalidPlansAreRefused()
        {
            var item = new PlanItem(new StreamDrill(), 1);
            var session = new PlanSession("A", new[] { item });

            Assert.Throws<ArgumentException>(() => new TrainingPlan("", "", new[] { session }).Validate());
            Assert.Throws<ArgumentException>(() => new TrainingPlan("P", "", Array.Empty<PlanSession>()).Validate());
            Assert.Throws<ArgumentException>(() => new TrainingPlan("P", "", new[] { new PlanSession("A", Array.Empty<PlanItem>()) }).Validate());
            Assert.Throws<ArgumentException>(() => new TrainingPlan("P", "", new[] { new PlanSession("A", new[] { item with { Sets = 0 } }) }).Validate());
            Assert.Throws<ArgumentException>(() => new TrainingPlan("P", "", new[] { new PlanSession("A", new[] { item with { Drill = new StreamDrill { Bpm = 1000 } } }) }).Validate());
            Assert.Throws<ArgumentException>(() => new TrainingPlan("P", "", new[] { new PlanSession("A", new[] { item with { Target = new PlanTarget(MinAccuracy: 2) } }) }).Validate());
            Assert.Throws<ArgumentException>(() => new TrainingPlan("P", "", new[] { new PlanSession("A", new[] { new PlanItem(new SpeedTestDrill { Seconds = 10 }, 1, new PlanTarget(150, null)) }) }).Validate());
            Assert.Throws<FormatException>(() => PlanJson.Deserialize("not json"));
        }

        // Damaged or hand-written plans: every hole is a FormatException, never a crash.
        [TestCase("""{"name":"P","description":"","sessions":[]}""")] // no version
        [TestCase("""{"version":1,"name":"P"}""")]
        [TestCase("""{"version":1,"name":"P","description":"","sessions":null}""")]
        [TestCase("""{"version":1,"name":"P","description":"","sessions":[null]}""")]
        [TestCase("""{"version":1,"name":"P","description":"","sessions":[{"name":"A","items":null}]}""")]
        [TestCase("""{"version":1,"name":"P","description":"","sessions":[{"name":"A","items":[null]}]}""")]
        [TestCase("""{"version":1,"name":"P","description":"","sessions":[{"name":"A","items":[{"drill":null,"sets":1,"target":null}]}]}""")]
        [TestCase("""{"version":1,"name":null,"description":"","sessions":[]}""")]
        public void TestMalformedJsonIsRefused(string json) => Assert.Throws<FormatException>(() => PlanJson.Deserialize(json));

        [Test]
        public void TestNotJson()
        {
            Assert.Throws<FormatException>(() => PlanJson.Deserialize("not json"));
        }
    }
}
