using System;
using System.Collections.Generic;
using NUnit.Framework;
using Offbeat.Core.Drills;
using Offbeat.Game.Reminders;
using Offbeat.Game.Store;
using Offbeat.Game.Tests.Store;
using Offbeat.Game.Tests.Visual;
using osu.Framework.Graphics;
using osu.Framework.Testing;

namespace Offbeat.Game.Tests.Reminders
{
    [TestFixture]
    public partial class ReminderServiceTest : OffbeatTestScene
    {
        private static readonly TimeZoneInfo zone = TimeZoneInfo.CreateCustomTimeZone("plus2", TimeSpan.FromHours(2), "plus2", "plus2");

        private TempDatabase? temp;
        private RunStore runs = null!;
        private PlanStore plans = null!;
        private FakeTray tray = null!;
        private ReminderService service = null!;
        private DateTimeOffset now;

        [SetUpSteps]
        public void SetUpSteps() => AddStep("set up", () =>
        {
            temp?.Dispose();
            temp = new TempDatabase();
            runs = new RunStore(temp.Database);
            plans = new PlanStore(temp.Database);
            tray = new FakeTray();
            now = new DateTimeOffset(2026, 12, 9, 19, 30, 0, TimeSpan.FromHours(2)); // 19:30 local

            Child = new TestDependencies((typeof(LocalDatabase), temp.Database), (typeof(RunStore), runs), (typeof(PlanStore), plans))
            {
                RelativeSizeAxes = Axes.Both,
                Child = service = new ReminderService(tray) { Zone = zone, Now = () => now },
            };
        });

        [Test]
        public void TestRemindsOnceADayAfterTheHour()
        {
            AddStep("check with no hour", () => service.Check());
            AddAssert("nothing", () => tray.Sent.Count == 0);
            AddStep("remind at 20:00", () => service.Hour = 20);
            AddStep("check at 19:30", () => service.Check());
            AddAssert("not yet", () => tray.Sent.Count == 0);
            AddStep("remind at 19:00 instead", () => service.Hour = 19);
            AddStep("check", () => service.Check());
            AddAssert("reminded", () => tray.Sent.Count == 1 && tray.Sent[0] == ("Time to practise", ReminderService.Message(0, null)));
            AddStep("check again", () => service.Check());
            AddAssert("only once", () => tray.Sent.Count == 1);
            AddStep("next day", () =>
            {
                now = now.AddDays(1);
                service.Check();
            });
            AddAssert("reminded again", () => tray.Sent.Count == 2);
        }

        [Test]
        public void TestNotWhileInUse()
        {
            bool inUse = true;
            AddStep("in use", () => service.InUse = () => inUse);
            AddStep("remind at 19:00, check", () =>
            {
                service.Hour = 19;
                service.Check();
            });
            AddAssert("nothing while in use", () => tray.Sent.Count == 0);
            AddStep("put away, check", () =>
            {
                inUse = false;
                service.Check();
            });
            AddAssert("reminded", () => tray.Sent.Count == 1);
        }

        [Test]
        public void TestNoReminderAfterPractice()
        {
            AddStep("played this morning", () => played(now.AddHours(-10)));
            AddStep("remind at 19:00", () => service.Hour = 19);
            AddStep("check", () => service.Check());
            AddAssert("nothing", () => tray.Sent.Count == 0);
        }

        [Test]
        public void TestMentionsTheStreakAndNextSession()
        {
            AddStep("played the last two days", () =>
            {
                played(now.AddDays(-1));
                played(now.AddDays(-2));
            });
            AddStep("follow a plan", () => plans.ActiveKey = plans.All()[0].Key);
            AddStep("remind at 19:00, check", () =>
            {
                service.Hour = 19;
                service.Check();
            });
            AddAssert("streak and session", () => service.LastSent == ReminderService.Message(2, $"{plans.All()[0].Plan.Name}, {plans.All()[0].Plan.Sessions[0].Name}"));
            AddAssert("worded", () => service.LastSent!.StartsWith("Your 2-day streak ends tonight", StringComparison.Ordinal));
        }

        [Test]
        public void TestDaysAreLocal()
        {
            // 23:30 local the day before is 21:30 UTC: still yesterday here, so today hasn't been played.
            AddStep("played late last night", () => played(new DateTimeOffset(2026, 12, 8, 23, 30, 0, TimeSpan.FromHours(2))));
            AddStep("remind at 19:00, check", () =>
            {
                service.Hour = 19;
                service.Check();
            });
            AddAssert("reminded, with yesterday's streak", () => service.LastSent == ReminderService.Message(1, null));
        }

        [Test]
        public void TestSettings()
        {
            AddAssert("off by default", () => service.Hour == null && !service.KeepInTray);
            AddStep("set", () =>
            {
                service.Hour = 21;
                service.KeepInTray = true;
            });
            AddAssert("kept", () => service.Hour == 21 && service.KeepInTray && temp!.Database.GetSetting(ReminderService.HOUR_SETTING) == "21");
            AddStep("off", () => service.Hour = null);
            AddAssert("off", () => service.Hour == null);
        }

        [TearDownSteps]
        public void TearDownSteps() => AddStep("clean up", () =>
        {
            Child = new osu.Framework.Graphics.Containers.Container();
            temp?.Dispose();
            temp = null;
        });

        private void played(DateTimeOffset at)
        {
            var run = runs.Save(RunStoreTest.Played(new StreamDrill { Bpm = 120, Notes = 16 }), null);
            temp!.Database.Use(c =>
            {
                using var command = c.CreateCommand();
                command.CommandText = "UPDATE drill_runs SET created_at = $at WHERE id = $id";
                command.Parameters.AddWithValue("$at", at.ToUnixTimeMilliseconds());
                command.Parameters.AddWithValue("$id", run.Id);
                return command.ExecuteNonQuery();
            });
        }
    }
}
