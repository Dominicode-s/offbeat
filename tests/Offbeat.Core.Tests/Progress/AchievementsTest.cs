using System;
using System.Linq;
using NUnit.Framework;
using Offbeat.Core.Drills;
using Offbeat.Core.Progress;

namespace Offbeat.Core.Tests.Progress
{
    [TestFixture]
    public class AchievementsTest
    {
        private static readonly DateTimeOffset start = new DateTimeOffset(2026, 12, 1, 18, 0, 0, TimeSpan.Zero);

        private static DrillSummary summary(double accuracy = 0.95, double ur = 100, int hits = 200, bool completed = true, double tps = 0, double topBpm = 0) =>
            new DrillSummary(accuracy, ur, 0, hits, hits, 0, 0, 0, hits, tps, topBpm, completed);

        private static AchievementHistory history(params AchievementRun[] runs) =>
            new AchievementHistory(runs, runs.Select(r => DateOnly.FromDateTime(r.At.UtcDateTime)).ToArray(), Array.Empty<DateTimeOffset>(), Array.Empty<DateTimeOffset>());

        private static string[] ids(AchievementHistory h) => Achievements.Of(h).Select(e => e.Achievement.Id).ToArray();

        [Test]
        public void TestNothingYet() => Assert.That(Achievements.Of(history()), Is.Empty);

        [Test]
        public void TestIdsAreUnique() => Assert.That(Achievements.ALL.Select(a => a.Id), Is.Unique);

        [Test]
        public void TestStreamTempos()
        {
            var h = history(
                new AchievementRun(start, new StreamDrill { Bpm = 210, Notes = 128 }, summary(accuracy: 0.85)), // too sloppy
                new AchievementRun(start.AddHours(1), new StreamDrill { Bpm = 200, Notes = 32 }, summary()), // too short
                new AchievementRun(start.AddHours(2), new StreamDrill { Bpm = 205, Notes = 64 }, summary()),
                new AchievementRun(start.AddHours(3), new StreamDrill { Bpm = 240, Notes = 64 }, summary(completed: false))); // stopped

            var earned = Achievements.Of(h).ToDictionary(e => e.Achievement.Id, e => e.At);
            Assert.That(earned["stream-180"], Is.EqualTo(start.AddHours(2)), "the sloppy one and the short one don't count");
            Assert.That(earned["stream-200"], Is.EqualTo(start.AddHours(2)));
            Assert.That(earned.ContainsKey("stream-230"), Is.False);
        }

        [Test]
        public void TestSteadiness()
        {
            Assert.That(ids(history(new AchievementRun(start, new StreamDrill(), summary(ur: 75, hits: 100)))), Does.Not.Contain("ur-80"), "too few hits");
            Assert.That(ids(history(new AchievementRun(start, new StreamDrill(), summary(ur: 75)))), Does.Contain("ur-80").And.Not.Contain("ur-60"));
            Assert.That(ids(history(new AchievementRun(start, new SpeedTestDrill { Taps = 200 }, summary(ur: 10)))), Does.Not.Contain("ur-80"), "speed tests have no UR to speak of");
        }

        [Test]
        public void TestSpeedAndLadders()
        {
            var h = history(
                new AchievementRun(start, new SpeedTestDrill { Seconds = 10 }, summary(tps: 13.2)),
                new AchievementRun(start.AddDays(1), new BpmLadderDrill(), summary(topBpm: 220)));
            Assert.That(ids(h), Is.SupersetOf(new[] { "speed-12", "ladder-220" }));
            Assert.That(ids(h), Does.Not.Contain("speed-15"));
        }

        [Test]
        public void TestStreaksAndCounts()
        {
            var runs = Enumerable.Range(0, 100).Select(i => new AchievementRun(start.AddMinutes(i), new StreamDrill(), summary(accuracy: 0.5))).ToArray();
            var days = Enumerable.Range(0, 8).Select(d => DateOnly.FromDateTime(start.UtcDateTime).AddDays(d)).ToArray();
            var h = new AchievementHistory(runs, days, new[] { start.AddDays(3), start.AddDays(1) }, Array.Empty<DateTimeOffset>());

            var earned = Achievements.Of(h).ToDictionary(e => e.Achievement.Id, e => e.At);
            Assert.That(earned["streak-7"].Date, Is.EqualTo(start.AddDays(6).Date), "reached on the seventh day");
            Assert.That(earned.ContainsKey("streak-30"), Is.False);
            Assert.That(earned["runs-100"], Is.EqualTo(runs.Max(r => r.At)));
            Assert.That(earned["offset"], Is.EqualTo(start.AddDays(1)), "the first one");
            Assert.That(earned["first-drill"], Is.EqualTo(runs.Min(r => r.At)));
        }

        [Test]
        public void TestRunsLeftToRunOutDontCount()
        {
            var untouched = new AchievementRun(start, new StreamDrill(), summary(hits: 0));
            Assert.That(ids(history(untouched)), Is.Empty);
        }

        [Test]
        public void TestShortSpeedTestsDontCount()
        {
            Assert.That(ids(history(new AchievementRun(start, new SpeedTestDrill { Taps = 10 }, summary(tps: 16)))), Does.Not.Contain("speed-12"));
            Assert.That(ids(history(new AchievementRun(start, new SpeedTestDrill { Seconds = 5 }, summary(tps: 16)))), Does.Not.Contain("speed-12"));
            Assert.That(ids(history(new AchievementRun(start, new SpeedTestDrill { Taps = 100 }, summary(tps: 16)))), Does.Contain("speed-15"));
        }

        [Test]
        public void TestALadderStoppedAfterClearingCounts() =>
            Assert.That(ids(history(new AchievementRun(start, new BpmLadderDrill(), summary(topBpm: 230, completed: false)))), Does.Contain("ladder-220"));

        [Test]
        public void TestSteadinessNeedsAccuracy() =>
            Assert.That(ids(history(new AchievementRun(start, new StreamDrill(), summary(ur: 50, accuracy: 0.7)))), Does.Not.Contain("ur-80"));

        [Test]
        public void TestStreaksAreDatedInTheirZone()
        {
            var newYork = TimeZoneInfo.CreateCustomTimeZone("minus5", TimeSpan.FromHours(-5), "minus5", "minus5");
            var days = Enumerable.Range(0, 7).Select(d => new DateOnly(2026, 12, 2).AddDays(d)).ToArray();
            var earned = Achievements.Of(new AchievementHistory(Array.Empty<AchievementRun>(), days, Array.Empty<DateTimeOffset>(), Array.Empty<DateTimeOffset>(), newYork));
            Assert.That(DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(earned.Single().At, newYork).DateTime), Is.EqualTo(new DateOnly(2026, 12, 8)));
        }

        [Test]
        public void TestDeathstreamAndPlans()
        {
            var h = new AchievementHistory(
                new[] { new AchievementRun(start, new DeathstreamDrill { Seconds = 60 }, summary()), new AchievementRun(start, new DeathstreamDrill { Seconds = 30 }, summary()) },
                Array.Empty<DateOnly>(), Array.Empty<DateTimeOffset>(), new[] { start.AddDays(20) });
            Assert.That(ids(h), Is.SupersetOf(new[] { "deathstream", "plan" }));
        }
    }
}
