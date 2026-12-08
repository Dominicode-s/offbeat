using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Offbeat.Core.Drills;
using Offbeat.Core.Scoring;
using Offbeat.Game.Progress;
using Offbeat.Game.Screens;
using Offbeat.Game.Store;
using Offbeat.Game.Tests.Store;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Screens;
using osu.Framework.Testing;

namespace Offbeat.Game.Tests.Visual
{
    [TestFixture]
    public partial class TestSceneProgress : OffbeatTestScene
    {
        private TempDatabase? temp;
        private string exportFolder = null!;

        [TestCase(new[] { 98.0, 100, 100 }, 0, 100, 97.8, 100.0)] // headroom stops at 100% accuracy
        [TestCase(new[] { 100.0, 100, 100 }, 0, 100, 90.0, 100.0)] // all at the limit: a span below it
        [TestCase(new[] { 3.0, 5, 4 }, 0, double.NaN, 2.8, 5.2)] // a floor that isn't reached changes nothing
        [TestCase(new[] { 0.5, 10, 5 }, 0, double.NaN, 0.0, 10.95)] // nor goes below zero for a rate
        public void TestChartRangeLimits(double[] values, double floor, double ceiling, double min, double max)
        {
            var start = new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
            var chart = new ProgressChart("Accuracy", values.Select((v, i) => new ChartPoint(start.AddDays(i), v)).ToList(), v => v.ToString(System.Globalization.CultureInfo.InvariantCulture),
                floor: floor, ceiling: double.IsNaN(ceiling) ? null : ceiling);

            Assert.That(chart.Range.Min, Is.EqualTo(min).Within(1e-9));
            Assert.That(chart.Range.Max, Is.EqualTo(max).Within(1e-9));
        }

        [Test]
        public void TestChartRangeAndReadout()
        {
            ProgressChart chart = null!;
            var start = new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

            AddStep("show", () => Child = new Container
            {
                RelativeSizeAxes = Axes.Both,
                Padding = new MarginPadding(48),
                Child = chart = new ProgressChart("Unstable rate", new[] { 120.0, 110, 98, 101, 92 }.Select((v, i) => new ChartPoint(start.AddDays(i), v)).ToList(),
                    v => v.ToString("0", System.Globalization.CultureInfo.InvariantCulture)),
            });
            AddAssert("latest by default", () => chart.Readout == "Latest 92");
            AddAssert("range with headroom", () => chart.Range.Min < 92 && chart.Range.Max > 120);
            AddUntilStep("line drawn where the values are", () =>
            {
                var line = chart.ChildrenOfType<osu.Framework.Graphics.Lines.Path>().SingleOrDefault();
                if (line?.Parent is not Drawable plot || line.Vertices.Count != 5)
                    return false;

                // Each vertex, through the path's own placement, back into the plot's space: where it's really drawn.
                var drawn = line.Vertices.Select(v => plot.ToLocalSpace(line.ToScreenSpace(line.PositionInBoundingBox(v)))).ToArray();

                // Axis 89.2 to 122.8 over 160 px: 120 is 13.3 px down, 92 is 146.7; first point at the left edge, last at the right.
                return Math.Abs(drawn[0].Y - 13.33f) < 1 && Math.Abs(drawn[4].Y - 146.67f) < 1
                       && Math.Abs(drawn[0].X) < 1 && Math.Abs(drawn[4].X - plot.DrawWidth) < 1;
            });
            AddStep("inspect the first", () => chart.Inspect(0));
            AddAssert("its date and value", () => chart.Readout.EndsWith("· 120", StringComparison.Ordinal) && chart.Readout.Contains("2026"));
            AddStep("leave", () => chart.ShowLatest());
            AddAssert("latest again", () => chart.Readout == "Latest 92");
        }

        [Test]
        public void TestResizingRebuildsSafely()
        {
            ProgressChart chart = null!;
            Container holder = null!;

            AddStep("show at 600 px", () => Child = holder = new Container
            {
                Width = 600,
                AutoSizeAxes = Axes.Y,
                Child = chart = new ProgressChart("UR", new[] { 100.0, 90, 95 }.Select((v, i) => new ChartPoint(DateTimeOffset.UnixEpoch.AddDays(i), v)).ToList(),
                    v => v.ToString("0", System.Globalization.CultureInfo.InvariantCulture)),
            });
            AddWaitStep("built", 2);
            AddStep("inspect", () => chart.Inspect(1));
            AddStep("narrower", () => holder.Width = 400);
            AddWaitStep("rebuilt", 3);
            AddStep("narrower again", () => holder.Width = 300);
            AddWaitStep("rebuilt again", 3);
            AddAssert("still alive", () => chart.IsAlive && chart.IsLoaded);
        }

        [Test]
        public void TestFlatAndEmptyCharts()
        {
            ProgressChart flat = null!, empty = null!;
            AddStep("show", () => Child = new FillFlowContainer
            {
                RelativeSizeAxes = Axes.Both,
                Direction = FillDirection.Vertical,
                Children = new Drawable[]
                {
                    flat = new ProgressChart("Flat", new[] { new ChartPoint(DateTimeOffset.UnixEpoch, 5), new ChartPoint(DateTimeOffset.UnixEpoch.AddDays(1), 5) }, v => v.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)),
                    empty = new ProgressChart("Empty", Array.Empty<ChartPoint>(), v => v.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                },
            });
            AddAssert("flat has a span", () => flat.Range.Max > flat.Range.Min);
            AddAssert("empty says so", () => empty.Readout.Length == 0);
        }

        [Test]
        public void TestScreenShowsHistoryAndExports()
        {
            ProgressScreen screen = null!;

            AddStep("store history", () =>
            {
                temp = new TempDatabase();
                exportFolder = Path.Combine(Path.GetTempPath(), "offbeat-tests", Guid.NewGuid().ToString("N"));
                var runs = new RunStore(temp.Database);
                var profiles = new ProfileStore(temp.Database);

                foreach (int error in new[] { 30, 20, 10 })
                    runs.Save(RunStoreTest.Played(new StreamDrill { Bpm = 120, Notes = 32 }, errorMs: error), null);
                runs.Save(RunStoreTest.Played(new StreamDrill { Bpm = 120, Notes = 32 }, errorMs: 5, completed: false), null);
                runs.Save(RunStoreTest.Played(new SingleTapDrill { Bpm = 120, Notes = 32 }), null);

                profiles.Save(profiles.Current(), TempDatabase.Finished(OffsetTestMode.Audio, 20), null);
                profiles.Save(profiles.Current(), TempDatabase.Finished(OffsetTestMode.Visual, 60), null);

                Child = new TestDependencies((typeof(RunStore), runs), (typeof(ProfileStore), profiles))
                {
                    RelativeSizeAxes = Axes.Both,
                    Child = new ScreenStack(screen = new ProgressScreen { ExportFolder = exportFolder }) { RelativeSizeAxes = Axes.Both },
                };
            });
            AddUntilStep("loaded", () => screen.IsLoaded);
            AddAssert("most recent drill selected", () => screen.Selected is SingleTapDrill);
            AddStep("choose the stream", () => screen.Select(new StreamDrill { Bpm = 120, Notes = 32 }));
            AddAssert("three finished runs charted", () => screen.Charts.First().Readout.StartsWith("Latest", StringComparison.Ordinal)
                                                          && screen.Charts.Count(c => c.Readout.Length > 0) >= 3);
            AddStep("export runs", () => screen.Export(runsOnly: true));
            AddAssert("all five runs written", () => File.ReadAllLines(screen.Exported[0]).Length == 6);
            AddStep("export offsets", () => screen.Export(runsOnly: false));
            AddAssert("both offset tests written", () => File.ReadAllLines(screen.Exported[0]).Length == 3);
            AddStep("clean up", () =>
            {
                Child = new Container();
                temp?.Dispose();
                if (Directory.Exists(exportFolder))
                    Directory.Delete(exportFolder, true);
            });
        }

        [Test]
        public void TestPracticeStreaksAndCalendar()
        {
            ProgressScreen screen = null!;
            var zone = TimeZoneInfo.CreateCustomTimeZone("plus2", TimeSpan.FromHours(2), "plus2", "plus2");
            var now = new DateTimeOffset(2026, 12, 9, 12, 0, 0, TimeSpan.FromHours(2)); // a Wednesday

            AddStep("played on some days", () =>
            {
                temp = new TempDatabase();
                var runs = new RunStore(temp.Database);
                var plans = new PlanStore(temp.Database);

                // Yesterday twice, the two days before, a gap, then four days in a row a week ago.
                foreach (int daysAgo in new[] { 1, 1, 2, 3, 6, 7, 8, 9 })
                {
                    var run = runs.Save(RunStoreTest.Played(new StreamDrill { Bpm = 120, Notes = 16 }), null);
                    temp.Database.Use(c =>
                    {
                        using var command = c.CreateCommand();
                        command.CommandText = "UPDATE drill_runs SET created_at = $at WHERE id = $id";
                        command.Parameters.AddWithValue("$at", now.AddDays(-daysAgo).ToUnixTimeMilliseconds());
                        command.Parameters.AddWithValue("$id", run.Id);
                        return command.ExecuteNonQuery();
                    });
                }

                plans.RecordSession("starter:x", 0, 0, 0); // finished now, this week

                Child = new TestDependencies((typeof(RunStore), runs), (typeof(PlanStore), plans))
                {
                    RelativeSizeAxes = Axes.Both,
                    Child = new ScreenStack(screen = new ProgressScreen { Zone = zone, Now = () => now }) { RelativeSizeAxes = Axes.Both },
                };
            });
            AddUntilStep("loaded", () => screen.IsLoaded);
            AddAssert("streak alive from yesterday", () => screen.CurrentStreak!.Value == "3 days");
            AddAssert("longest", () => screen.LongestStreak!.Value == "4 days");
            AddAssert("this week: Monday and Tuesday", () => screen.ThisWeek!.Value.StartsWith("2/7 days, 3 runs", StringComparison.Ordinal));
            AddAssert("total in the calendar", () => screen.Heatmap!.Readout == "8 runs in the last 26 weeks");
            AddAssert("achievements listed", () => screen.AchievementLines.Count == Core.Progress.Achievements.ALL.Count
                                                   && screen.AchievementLines.Contains("Off the mark: Earned 30 Nov 2026")
                                                   && screen.AchievementLines.Contains("Stream 200: Finish a stream of 64 notes or more at 200 BPM, with 90% accuracy."));
            AddStep("inspect yesterday", () => screen.Heatmap!.Inspect(new DateOnly(2026, 12, 8)));
            AddAssert("its runs", () => screen.Heatmap!.Readout == "Tue 8 Dec 2026 · 2 runs");
            AddStep("clean up", () =>
            {
                Child = new Container();
                temp?.Dispose();
            });
        }
    }
}
