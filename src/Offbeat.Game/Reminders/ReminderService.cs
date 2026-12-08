using System;
using System.Globalization;
using System.Linq;
using Offbeat.Core.Training;
using Offbeat.Game.Store;
using osu.Framework.Allocation;
using osu.Framework.Graphics;
using osu.Framework.Logging;

namespace Offbeat.Game.Reminders
{
    /// <summary>
    /// The daily practice reminder: at the chosen hour, if nothing's been played today, a notification from the tray icon.
    /// Also keeps the "keep running in the tray" choice. Only works while Offbeat is running.
    /// </summary>
    public partial class ReminderService : Component
    {
        public const string HOUR_SETTING = "reminder.hour";
        public const string LAST_SETTING = "reminder.last";
        public const string TRAY_SETTING = "tray.keep";

        private const double check_every_ms = 30_000;

        [Resolved(CanBeNull = true)]
        private LocalDatabase? database { get; set; }

        [Resolved(CanBeNull = true)]
        private RunStore? runs { get; set; }

        [Resolved(CanBeNull = true)]
        private PlanStore? plans { get; set; }

        private double sinceCheck;

        public ReminderService(ITray? tray)
        {
            Tray = tray;
        }

        /// <summary>The tray icon reminders come from; null where there isn't one (then there are no reminders).</summary>
        public ITray? Tray { get; }

        /// <summary>The time zone and clock (for tests).</summary>
        public TimeZoneInfo Zone { get; init; } = TimeZoneInfo.Local;

        public Func<DateTimeOffset> Now { get; init; } = () => DateTimeOffset.Now;

        /// <summary>Whether the player is using Offbeat right now (focused, or mid-drill): no reminder then, it'd only interrupt.</summary>
        public Func<bool> InUse { get; set; } = () => false;

        /// <summary>The hour (local time) to remind at, or null for no reminder.</summary>
        public int? Hour
        {
            get => int.TryParse(database?.GetSetting(HOUR_SETTING), NumberStyles.None, CultureInfo.InvariantCulture, out int h) && h is >= 0 and < 24 ? h : null;
            set => database?.SetSetting(HOUR_SETTING, value?.ToString(CultureInfo.InvariantCulture) ?? string.Empty);
        }

        /// <summary>Whether closing the window leaves Offbeat running in the tray.</summary>
        public bool KeepInTray
        {
            get => Tray?.IsShown == true && database?.GetSetting(TRAY_SETTING) == "1";
            set => database?.SetSetting(TRAY_SETTING, value ? "1" : string.Empty);
        }

        /// <summary>The last reminder's text (for tests).</summary>
        public string? LastSent { get; private set; }

        protected override void Update()
        {
            base.Update();

            sinceCheck += Time.Elapsed;
            if (sinceCheck < check_every_ms)
                return;

            sinceCheck = 0;
            Check();
        }

        /// <summary>Sends today's reminder if it's due.</summary>
        public void Check()
        {
            if (Tray == null || database == null || InUse())
                return;

            try
            {
                if (Hour is not int hour)
                    return;

                var now = TimeZoneInfo.ConvertTime(Now(), Zone);
                var today = DateOnly.FromDateTime(now.DateTime);
                DateOnly? last = DateOnly.TryParseExact(database.GetSetting(LAST_SETTING), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

                // Cheap checks first: the run history is only read once it's time.
                if (!ReminderSchedule.IsDue(now.DateTime, hour, last, practisedToday: false))
                    return;

                var calendar = new PracticeCalendar((runs?.PlayedAt() ?? Array.Empty<DateTimeOffset>()).Select(t => PracticeCalendar.LocalDay(t, Zone)));
                database.SetSetting(LAST_SETTING, today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                if (calendar.PractisedOn(today))
                    return;

                LastSent = Message(calendar.CurrentStreak(today), plans?.Active is PlanEntry plan ? next(plan) : null);
                Tray.Notify("Time to practise", LastSent);
            }
            catch (Exception e) when (e is Microsoft.Data.Sqlite.SqliteException or InvalidOperationException)
            {
                Logger.Error(e, "Couldn't check the practice reminder.");
            }
        }

        /// <summary>The reminder's text.</summary>
        public static string Message(int streak, string? nextSession)
        {
            string start = streak > 0
                ? $"Your {streak.ToString(CultureInfo.InvariantCulture)}-day streak ends tonight unless you play a drill today."
                : "A few minutes of drills today keeps the rust off.";
            return nextSession == null ? start : $"{start} Next up: {nextSession}.";
        }

        private string? next(PlanEntry plan)
        {
            int index = plans!.NextSession(plan.Key);
            return index < plan.Plan.Sessions.Count ? $"{plan.Plan.Name}, {plan.Plan.Sessions[index].Name}" : null;
        }
    }
}
