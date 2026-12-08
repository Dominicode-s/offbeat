using System;
using System.Collections.Generic;
using System.Linq;

namespace Offbeat.Core.Training
{
    /// <summary>A week's practice: days practised, runs, and plan sessions finished.</summary>
    public readonly record struct PracticeWeek(DateOnly Monday, int Days, int Runs, int Sessions);

    /// <summary>
    /// Which days the player practised (a day counts with one run or more, by the player's own calendar), for streaks,
    /// the activity heatmap and weekly summaries.
    /// </summary>
    public sealed class PracticeCalendar
    {
        private readonly Dictionary<DateOnly, int> runs;
        private readonly Dictionary<DateOnly, int> sessions;

        /// <param name="runDays">The local date of each run.</param>
        /// <param name="sessionDays">The local date of each finished plan session.</param>
        public PracticeCalendar(IEnumerable<DateOnly> runDays, IEnumerable<DateOnly>? sessionDays = null)
        {
            ArgumentNullException.ThrowIfNull(runDays);
            runs = runDays.GroupBy(d => d).ToDictionary(g => g.Key, g => g.Count());
            sessions = (sessionDays ?? Array.Empty<DateOnly>()).GroupBy(d => d).ToDictionary(g => g.Key, g => g.Count());
        }

        /// <summary>The local date of <paramref name="at"/> in <paramref name="zone"/>.</summary>
        public static DateOnly LocalDay(DateTimeOffset at, TimeZoneInfo zone) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, zone).DateTime);

        /// <summary>The Monday starting <paramref name="day"/>'s week.</summary>
        public static DateOnly MondayOf(DateOnly day) => day.AddDays(-(((int)day.DayOfWeek + 6) % 7));

        public int RunsOn(DateOnly day) => runs.GetValueOrDefault(day);

        public bool PractisedOn(DateOnly day) => runs.ContainsKey(day);

        /// <summary>The most runs on one day (for scaling the heatmap).</summary>
        public int MostRunsInADay => runs.Count == 0 ? 0 : runs.Values.Max();

        /// <summary>
        /// Days in a row practised up to <paramref name="today"/>. Today not practised yet doesn't break it: the streak
        /// is still alive until today ends.
        /// </summary>
        public int CurrentStreak(DateOnly today)
        {
            var day = PractisedOn(today) ? today : today.AddDays(-1);
            int streak = 0;
            while (PractisedOn(day))
            {
                streak++;
                day = day.AddDays(-1);
            }

            return streak;
        }

        /// <summary>The most days in a row ever practised.</summary>
        public int LongestStreak
        {
            get
            {
                int longest = 0, current = 0;
                DateOnly? previous = null;
                foreach (var day in runs.Keys.Order())
                {
                    current = previous is DateOnly p && p.AddDays(1) == day ? current + 1 : 1;
                    longest = Math.Max(longest, current);
                    previous = day;
                }

                return longest;
            }
        }

        /// <summary>The week (Monday to Sunday) containing <paramref name="day"/>.</summary>
        public PracticeWeek Week(DateOnly day)
        {
            var monday = MondayOf(day);
            var days = Enumerable.Range(0, 7).Select(monday.AddDays).ToList();
            return new PracticeWeek(monday, days.Count(PractisedOn), days.Sum(RunsOn), days.Sum(d => sessions.GetValueOrDefault(d)));
        }
    }

    /// <summary>When the daily reminder is due.</summary>
    public static class ReminderSchedule
    {
        /// <summary>Hours a reminder can be set for.</summary>
        public static readonly IReadOnlyList<int> HOURS = new[] { 8, 12, 16, 17, 18, 19, 20, 21, 22 };

        /// <summary>
        /// Whether to remind the player now: a reminder hour is set, it's that hour or later today, they haven't practised
        /// today, and they haven't been reminded today already.
        /// </summary>
        public static bool IsDue(DateTime nowLocal, int? hour, DateOnly? lastReminded, bool practisedToday)
        {
            var today = DateOnly.FromDateTime(nowLocal);
            return hour is int h && nowLocal.Hour >= h && !practisedToday && lastReminded != today;
        }
    }
}
