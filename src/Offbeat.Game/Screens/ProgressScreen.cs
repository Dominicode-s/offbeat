using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Offbeat.Core.Drills;
using Offbeat.Core.Scoring;
using Offbeat.Core.Training;
using Offbeat.Game.Drills;
using Offbeat.Game.Graphics;
using Offbeat.Game.Progress;
using Offbeat.Game.Store;
using osu.Framework.Allocation;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Graphics.Sprites;
using osu.Framework.Logging;

namespace Offbeat.Game.Screens
{
    /// <summary>
    /// How you're getting on: each drill's results over time, your top comfortable speed, your offset history, and CSV
    /// exports of everything.
    /// </summary>
    public partial class ProgressScreen : OffbeatScreen
    {
        private const int drills_listed = 8;
        private static readonly CultureInfo invariant = CultureInfo.InvariantCulture;

        public override string Title => "Progress";

        [Resolved(CanBeNull = true)]
        private RunStore? runs { get; set; }

        [Resolved(CanBeNull = true)]
        private ProfileStore? profiles { get; set; }

        [Resolved(CanBeNull = true)]
        private PlanStore? plans { get; set; }

        /// <summary>The time zone days are counted in (for tests).</summary>
        public TimeZoneInfo Zone { get; init; } = TimeZoneInfo.Local;

        /// <summary>The time now (for tests).</summary>
        public Func<DateTimeOffset> Now { get; init; } = () => DateTimeOffset.Now;

        private FillFlowContainer drillList = null!, drillCharts = null!;
        private readonly Dictionary<DrillSpec, ListRow> drillRows = new Dictionary<DrillSpec, ListRow>();
        private Container ladderChart = null!, offsetChart = null!, practice = null!;
        private FillFlowContainer achievements = null!;

        [Resolved(CanBeNull = true)]
        private LocalDatabase? database { get; set; }

        /// <summary>The achievements as listed, "Title: earned d MMM yyyy" or "Title: description" (for tests).</summary>
        public IReadOnlyList<string> AchievementLines { get; private set; } = Array.Empty<string>();
        private SpriteText exportMessage = null!;

        /// <summary>The drill whose history is shown.</summary>
        public DrillSpec? Selected { get; private set; }

        /// <summary>The charts on screen (for tests).</summary>
        public IEnumerable<ProgressChart> Charts => drillCharts.OfType<ProgressChart>().Concat(ladderChart.OfType<ProgressChart>()).Concat(offsetChart.OfType<ProgressChart>());

        /// <summary>The practice streak and calendar (for tests).</summary>
        public Stat? CurrentStreak { get; private set; }

        public Stat? LongestStreak { get; private set; }

        public Stat? ThisWeek { get; private set; }

        public ActivityHeatmap? Heatmap { get; private set; }

        /// <summary>The last export's file paths (for tests).</summary>
        public IReadOnlyList<string> Exported { get; private set; } = Array.Empty<string>();

        /// <summary>Where exports are written. Documents\Offbeat unless a test says otherwise.</summary>
        public string ExportFolder { get; set; } = CsvExport.Folder;

        [BackgroundDependencyLoader]
        private void load()
        {
            Body.Child = new FillFlowContainer
            {
                RelativeSizeAxes = Axes.X,
                AutoSizeAxes = Axes.Y,
                Direction = FillDirection.Vertical,
                Spacing = new osuTK.Vector2(0, 40),
                Children = new Drawable[]
                {
                    section("Practice", practice = new Container { RelativeSizeAxes = Axes.X, AutoSizeAxes = Axes.Y }),
                    section("Drills", new FillFlowContainer
                    {
                        RelativeSizeAxes = Axes.X,
                        AutoSizeAxes = Axes.Y,
                        Direction = FillDirection.Vertical,
                        Spacing = new osuTK.Vector2(0, 20),
                        Children = new Drawable[]
                        {
                            drillList = new FillFlowContainer
                            {
                                Width = Paragraph.MEASURE,
                                AutoSizeAxes = Axes.Y,
                                Direction = FillDirection.Vertical,
                            },
                            drillCharts = new FillFlowContainer
                            {
                                RelativeSizeAxes = Axes.X,
                                AutoSizeAxes = Axes.Y,
                                Direction = FillDirection.Vertical,
                                Spacing = new osuTK.Vector2(0, 28),
                            },
                        },
                    }),
                    section("Top comfortable speed (BPM ladders)", ladderChart = new Container { RelativeSizeAxes = Axes.X, AutoSizeAxes = Axes.Y }),
                    section("Offset", offsetChart = new Container { RelativeSizeAxes = Axes.X, AutoSizeAxes = Axes.Y }),
                    section("Achievements", achievements = new FillFlowContainer
                    {
                        RelativeSizeAxes = Axes.X,
                        AutoSizeAxes = Axes.Y,
                        Direction = FillDirection.Full,
                        Spacing = new osuTK.Vector2(32, 16),
                    }),
                    section("Export", new FillFlowContainer
                    {
                        AutoSizeAxes = Axes.Both,
                        Direction = FillDirection.Vertical,
                        Spacing = new osuTK.Vector2(0, 8),
                        Children = new Drawable[]
                        {
                            new FillFlowContainer
                            {
                                AutoSizeAxes = Axes.Both,
                                Direction = FillDirection.Horizontal,
                                Spacing = new osuTK.Vector2(8, 0),
                                Children = new Drawable[]
                                {
                                    new OffbeatButton("Export drill runs (CSV)", () => Export(runsOnly: true)),
                                    new OffbeatButton("Export offset tests (CSV)", () => Export(runsOnly: false)),
                                },
                            },
                            exportMessage = new SpriteText { Font = OffbeatFont.Sans(OffbeatFont.BODY), Colour = OffbeatColours.MUTED },
                        },
                    }),
                },
            };

            showPractice();
            showAchievements();
            showDrills();
            showLadders();
            showOffsets();
        }

        /// <summary>Shows <paramref name="spec"/>'s history.</summary>
        public void Select(DrillSpec spec)
        {
            Selected = spec ?? throw new ArgumentNullException(nameof(spec));
            drillCharts.Clear();

            foreach (var (key, row) in drillRows)
                row.Selected = key == spec;

            var history = safely(() => runs?.History(spec), Array.Empty<StoredRun>())!;
            drillCharts.Add(new SpriteText { Text = spec.Describe(), Font = OffbeatFont.Sans(OffbeatFont.LEAD, FontWeight.Medium), Colour = OffbeatColours.PAPER });

            switch (spec)
            {
                case SpeedTestDrill:
                    drillCharts.Add(new ProgressChart("Taps per second", points(history, s => s.TapsPerSecond), v => v.ToString("0.00", invariant), floor: 0));
                    break;

                case BpmLadderDrill:
                    // Runs that cleared nothing have no top set to chart.
                    var cleared = history.Where(r => r.Summary.TopBpm > 0).ToList();
                    drillCharts.Add(new ProgressChart("Top BPM cleared", points(cleared, s => s.TopBpm), v => v.ToString("0", invariant)));
                    drillCharts.Add(new ProgressChart("Unstable rate at the top set (lower is better)", points(cleared, s => s.TopSetUnstableRate), v => v.ToString("0", invariant), floor: 0));
                    break;

                default:
                    // OD changes accuracy, so only runs at one OD (the latest's) share a chart. UR hardly depends on it: all runs.
                    var accuracy = spec is AlternateCheckDrill { Strict: false } ? (Func<DrillSummary, double>)(s => s.KeyedAccuracy) : s => s.Accuracy;
                    double od = history.Count > 0 ? history[^1].OverallDifficulty : 8;
                    var atOd = history.Where(r => r.OverallDifficulty == od).ToList();
                    drillCharts.Add(new ProgressChart($"Accuracy at OD {od.ToString("0.#", invariant)}", points(atOd, s => accuracy(s) * 100), v => v.ToString("0.0", invariant) + "%", floor: 0, ceiling: 100));
                    drillCharts.Add(new ProgressChart("Unstable rate, any OD (lower is better)", points(history, s => s.UnstableRate), v => v.ToString("0", invariant), floor: 0));
                    break;
            }
        }

        /// <summary>Writes the runs or offset results to a CSV file.</summary>
        public void Export(bool runsOnly)
        {
            try
            {
                var names = (profiles?.Profiles() ?? Array.Empty<HardwareProfile>()).ToDictionary(p => p.Id, p => p.Name);
                var allRuns = runsOnly ? runs?.All() ?? Array.Empty<StoredRun>() : Array.Empty<StoredRun>();
                var allResults = runsOnly ? Array.Empty<OffsetResult>() : profiles?.Results() ?? Array.Empty<OffsetResult>();

                if (allRuns.Count + allResults.Count == 0)
                {
                    Exported = Array.Empty<string>();
                    exportMessage.Text = runsOnly ? "No drill runs to export yet." : "No offset tests to export yet.";
                    return;
                }

                string path = runsOnly
                    ? CsvExport.Write(ExportFolder, "offbeat-runs", CsvExport.Runs(allRuns, names), DateTimeOffset.Now)
                    : CsvExport.Write(ExportFolder, "offbeat-offsets", CsvExport.Offsets(allResults, names), DateTimeOffset.Now);

                Exported = new[] { path };
                exportMessage.Text = $"Saved to {path}";
            }
            catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException or InvalidOperationException)
            {
                Logger.Error(e, "Couldn't export.");
                exportMessage.Text = "Couldn't export: " + e.Message;
            }
        }

        private void showAchievements()
        {
            var earned = new AchievementTracker(database, runs, profiles, plans) { Zone = Zone }.Earned().ToDictionary(e => e.Achievement.Id, e => e.At);
            var lines = new List<string>();
            achievements.Clear();

            foreach (var a in Core.Progress.Achievements.ALL)
            {
                bool got = earned.TryGetValue(a.Id, out var at);
                string detail = got ? "Earned " + TimeZoneInfo.ConvertTime(at, Zone).ToString("d MMM yyyy", invariant) : a.Description;
                lines.Add($"{a.Title}: {detail}");

                achievements.Add(new FillFlowContainer
                {
                    Width = 260,
                    AutoSizeAxes = Axes.Y,
                    Direction = FillDirection.Vertical,
                    Spacing = new osuTK.Vector2(0, 4),
                    Children = new Drawable[]
                    {
                        new SpriteText { Text = a.Title, Font = OffbeatFont.Sans(OffbeatFont.BODY), Colour = got ? OffbeatColours.PAPER : OffbeatColours.MUTED },
                        new TextFlowContainer(t =>
                        {
                            t.Font = OffbeatFont.Sans(OffbeatFont.LABEL);
                            t.Colour = OffbeatColours.MUTED;
                        })
                        {
                            RelativeSizeAxes = Axes.X,
                            AutoSizeAxes = Axes.Y,
                            LineSpacing = Paragraph.LineSpacingFor(OffbeatFont.LABEL),
                            Text = detail,
                        },
                    },
                });
            }

            AchievementLines = lines;
        }

        private void showPractice()
        {
            var runDays = safely(() => runs?.PlayedAt(), Array.Empty<DateTimeOffset>())!.Select(t => PracticeCalendar.LocalDay(t, Zone));
            var sessionDays = safely(() => plans?.SessionsFinishedAt(), Array.Empty<DateTimeOffset>())!.Select(t => PracticeCalendar.LocalDay(t, Zone));
            var calendar = new PracticeCalendar(runDays, sessionDays);
            var today = PracticeCalendar.LocalDay(Now(), Zone);

            var week = calendar.Week(today);
            var last = calendar.Week(today.AddDays(-7));
            int streak = calendar.CurrentStreak(today);

            practice.Child = new FillFlowContainer
            {
                RelativeSizeAxes = Axes.X,
                AutoSizeAxes = Axes.Y,
                Direction = FillDirection.Vertical,
                Spacing = new osuTK.Vector2(0, 24),
                Children = new Drawable[]
                {
                    new FillFlowContainer
                    {
                        AutoSizeAxes = Axes.Both,
                        Direction = FillDirection.Horizontal,
                        Spacing = new osuTK.Vector2(48, 0),
                        Children = new Drawable[]
                        {
                            CurrentStreak = new Stat("Streak") { Value = days(streak), Highlighted = streak > 0 },
                            LongestStreak = new Stat("Longest streak") { Value = days(calendar.LongestStreak) },
                            ThisWeek = new Stat("This week") { Value = describe(week) },
                            new Stat("Last week") { Value = describe(last) },
                        },
                    },
                    new SpriteText
                    {
                        Text = streak > 0 && !calendar.PractisedOn(today) ? "Play a drill today to keep your streak going." : string.Empty,
                        Font = OffbeatFont.Sans(OffbeatFont.BODY),
                        Colour = OffbeatColours.MUTED,
                    },
                    Heatmap = new ActivityHeatmap(calendar, today),
                },
            };

            static string days(int count) => count == 1 ? "1 day" : $"{count.ToString(invariant)} days";

            static string describe(PracticeWeek w) => $"{w.Days.ToString(invariant)}/7 days, {w.Runs.ToString(invariant)} runs"
                                                     + (w.Sessions > 0 ? $", {w.Sessions.ToString(invariant)} {(w.Sessions == 1 ? "session" : "sessions")}" : string.Empty);
        }

        private void showDrills()
        {
            var played = safely(() => runs?.Drills(), Array.Empty<(DrillSpec, int)>())!;
            drillList.Clear();
            drillRows.Clear();

            if (played.Count == 0)
            {
                drillCharts.Add(new SpriteText { Text = "Finish a drill and its results will show here.", Font = OffbeatFont.Sans(OffbeatFont.BODY), Colour = OffbeatColours.MUTED });
                return;
            }

            foreach (var (spec, count) in played.Take(drills_listed))
            {
                var chosen = spec;
                var row = new ListRow($"{spec.Describe()} · {count.ToString(invariant)} {(count == 1 ? "run" : "runs")}", () => Select(chosen));
                drillRows[spec] = row;
                drillList.Add(row);
            }

            Select(played[0].Spec);
        }

        private void showLadders()
        {
            // Every ladder, whatever its settings: the tempo cleared is comparable.
            var ladders = safely(() => runs?.All(), Array.Empty<StoredRun>())!
                .Where(r => r.Spec is BpmLadderDrill && r.Summary.Completed && r.Summary.TopBpm > 0)
                .ToList();

            ladderChart.Child = new ProgressChart("Highest tempo cleared", points(ladders, s => s.TopBpm), v => v.ToString("0", invariant) + " BPM");
        }

        private void showOffsets()
        {
            HardwareProfile? profile = safely(() => profiles?.IsAvailable == true ? profiles.Current() : null, null);
            var results = profile == null
                ? new List<OffsetResult>()
                : safely(() => profiles!.Results(profile), Array.Empty<OffsetResult>())!
                  // Only results the Offset screen would have recommended (not ones a whole beat out, or clamped).
                  .Where(r => r.Mode == OffsetTestMode.Audio && OffsetRecommendation.IsReliable(r.MeanNanos, 60e9 / r.Bpm))
                  .ToList();

            offsetChart.Child = new ProgressChart(
                profile == null ? "Recommended osu!lazer offset" : $"Recommended osu!lazer offset ({profile.Name})",
                results.Select(r => new ChartPoint(r.CreatedAt, r.RecommendedLazer)).ToList(),
                v => v.ToString("+0;−0;0", invariant) + " ms");
        }

        private static List<ChartPoint> points(IEnumerable<StoredRun> runs, Func<DrillSummary, double> value) =>
            runs.Select(r => new ChartPoint(r.CreatedAt, value(r.Summary))).Where(p => double.IsFinite(p.Value)).ToList();

        private static T? safely<T>(Func<T?> read, T? fallback)
        {
            try
            {
                return read() ?? fallback;
            }
            catch (Exception e) when (e is Microsoft.Data.Sqlite.SqliteException or InvalidOperationException or ArgumentException)
            {
                Logger.Error(e, "Couldn't read progress.");
                return fallback;
            }
        }

        private static FillFlowContainer section(string title, Drawable content) => new FillFlowContainer
        {
            RelativeSizeAxes = Axes.X,
            AutoSizeAxes = Axes.Y,
            Direction = FillDirection.Vertical,
            Spacing = new osuTK.Vector2(0, 12),
            Children = new[]
            {
                new SpriteText { Text = title, Font = OffbeatFont.Sans(OffbeatFont.LEAD, FontWeight.Medium), Colour = OffbeatColours.PAPER },
                content,
            },
        };
    }
}
