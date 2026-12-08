using System;
using System.Linq;
using NUnit.Framework;
using Offbeat.Core.Training;

namespace Offbeat.Core.Tests.Training
{
    [TestFixture]
    public class PracticeCalendarTest
    {
        private static readonly DateOnly today = new DateOnly(2026, 12, 9); // a Wednesday

        private static PracticeCalendar days(params int[] daysAgo) => new PracticeCalendar(daysAgo.Select(d => today.AddDays(-d)));

        [Test]
        public void TestNothingPractised()
        {
            var calendar = days();
            Assert.That(calendar.CurrentStreak(today), Is.Zero);
            Assert.That(calendar.LongestStreak, Is.Zero);
            Assert.That(calendar.MostRunsInADay, Is.Zero);
        }

        [Test]
        public void TestStreakIncludingToday() => Assert.That(days(0, 0, 1, 2, 4).CurrentStreak(today), Is.EqualTo(3));

        [Test]
        public void TestTodayNotYetPractisedKeepsYesterdaysStreak() => Assert.That(days(1, 2, 3).CurrentStreak(today), Is.EqualTo(3));

        [Test]
        public void TestMissingYesterdayBreaksIt() => Assert.That(days(2, 3, 4).CurrentStreak(today), Is.Zero);

        [Test]
        public void TestLongestStreak()
        {
            var calendar = days(0, 5, 6, 7, 8, 10, 11);
            Assert.That(calendar.LongestStreak, Is.EqualTo(4));
            Assert.That(calendar.CurrentStreak(today), Is.EqualTo(1));
        }

        [Test]
        public void TestCountsAndWeeks()
        {
            var calendar = new PracticeCalendar(
                new[] { 0, 0, 0, 2, 3, 7, 9 }.Select(d => today.AddDays(-d)),
                new[] { today, today.AddDays(-9) });

            Assert.That(calendar.RunsOn(today), Is.EqualTo(3));
            Assert.That(calendar.MostRunsInADay, Is.EqualTo(3));

            // Monday 7 Dec to Sunday 13 Dec: today (3), Monday (1). Sunday 6 Dec belongs to the week before.
            Assert.That(calendar.Week(today), Is.EqualTo(new PracticeWeek(new DateOnly(2026, 12, 7), 2, 4, 1)));
            Assert.That(calendar.Week(today.AddDays(-7)), Is.EqualTo(new PracticeWeek(new DateOnly(2026, 11, 30), 3, 3, 1)));
        }

        [TestCase(2026, 12, 7, 2026, 12, 7)] // Monday
        [TestCase(2026, 12, 13, 2026, 12, 7)] // Sunday
        [TestCase(2027, 1, 1, 2026, 12, 28)] // across a year
        public void TestMondayOf(int y, int m, int d, int my, int mm, int md) =>
            Assert.That(PracticeCalendar.MondayOf(new DateOnly(y, m, d)), Is.EqualTo(new DateOnly(my, mm, md)));

        [Test]
        public void TestLocalDayUsesTheZone()
        {
            var at = new DateTimeOffset(2026, 12, 9, 23, 30, 0, TimeSpan.Zero);
            var tokyo = TimeZoneInfo.CreateCustomTimeZone("plus9", TimeSpan.FromHours(9), "plus9", "plus9");
            Assert.That(PracticeCalendar.LocalDay(at, TimeZoneInfo.Utc), Is.EqualTo(new DateOnly(2026, 12, 9)));
            Assert.That(PracticeCalendar.LocalDay(at, tokyo), Is.EqualTo(new DateOnly(2026, 12, 10)));
        }

        [TestCase(18, 19, null, false, true)] // past the hour, not practised
        [TestCase(18, 17, null, false, false)] // not yet
        [TestCase(null, 23, null, false, false)] // off
        [TestCase(18, 19, null, true, false)] // practised already
        [TestCase(18, 19, 0, false, false)] // reminded today
        [TestCase(18, 19, 1, false, true)] // reminded yesterday
        public void TestReminderDue(int? hour, int nowHour, int? remindedDaysAgo, bool practised, bool due) =>
            Assert.That(ReminderSchedule.IsDue(today.ToDateTime(new TimeOnly(nowHour, 5)), hour,
                remindedDaysAgo is int ago ? today.AddDays(-ago) : null, practised), Is.EqualTo(due));
    }
}
