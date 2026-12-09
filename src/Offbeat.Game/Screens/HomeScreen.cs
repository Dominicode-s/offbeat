using System;
using System.Globalization;
using System.Linq;
using Offbeat.Core.Scoring;
using Offbeat.Core.Training;
using Offbeat.Game.Audio;
using Offbeat.Game.Drills;
using Offbeat.Game.Graphics;
using Offbeat.Game.Input;
using Offbeat.Game.Offset;
using Offbeat.Game.Shell;
using Offbeat.Game.Store;
using osu.Framework.Allocation;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Graphics.Sprites;
using osu.Framework.Logging;

namespace Offbeat.Game.Screens
{
    /// <summary>
    /// Where you are: your offset, the next session of the plan you follow, your streak and your last drill, each with the
    /// way in to it. Anything that needs doing (test again, an update) sits above.
    /// </summary>
    public partial class HomeScreen : OffbeatScreen
    {
        private const float column_width = 420;

        private static readonly CultureInfo invariant = CultureInfo.InvariantCulture;

        public override string Title => "Home";

        [Resolved]
        private TimedInputPump timedInput { get; set; } = null!;

        [Resolved]
        private MetronomeHost metronome { get; set; } = null!;

        [Resolved(CanBeNull = true)]
        private LocalDatabase? database { get; set; }

        [Resolved(CanBeNull = true)]
        private ProfileStore? profiles { get; set; }

        [Resolved(CanBeNull = true)]
        private PlanStore? plans { get; set; }

        [Resolved(CanBeNull = true)]
        private RunStore? runs { get; set; }

        [Resolved(CanBeNull = true)]
        private OffbeatShell? shell { get; set; }

        /// <summary>The audio-output re-test reminder.</summary>
        public RetestReminder Reminder { get; private set; } = null!;

        /// <summary>The time zone days are counted in (for tests).</summary>
        public TimeZoneInfo Zone { get; init; } = TimeZoneInfo.Local;

        /// <summary>Now (for tests).</summary>
        public Func<DateTimeOffset> Now { get; init; } = () => DateTimeOffset.Now;

        private SpriteText status = null!;
        private FillFlowContainer notices = null!, overview = null!;
        private Container checklist = null!;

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
                    notices = new FillFlowContainer
                    {
                        AutoSizeAxes = Axes.Both,
                        Direction = FillDirection.Vertical,
                        Spacing = new osuTK.Vector2(0, 12),
                        Children = new Drawable[]
                        {
                            Reminder = new RetestReminder(),
                            new Notice(OffbeatColours.HIT_50) { Text = database?.Problem ?? string.Empty },
                            new Updates.UpdatePanel(),
                        },
                    },
                    checklist = new Container { RelativeSizeAxes = Axes.X, AutoSizeAxes = Axes.Y },
                    overview = new FillFlowContainer
                    {
                        RelativeSizeAxes = Axes.X,
                        AutoSizeAxes = Axes.Y,
                        Direction = FillDirection.Full,
                        Spacing = new osuTK.Vector2(64, 48),
                    },
                    status = new SpriteText { Font = OffbeatFont.Sans(OffbeatFont.LABEL), Colour = OffbeatColours.MUTED },
                },
            };

            showOverview();
        }

        /// <summary>The checklist (while getting started) and the overview, worked out afresh: on load, and once the checklist is hidden.</summary>
        private void showOverview()
        {
            // Done means what the overview itself would show: an audio offset for this profile, a plan that's still there.
            bool measured = safely(() => profiles?.IsAvailable == true ? profiles.LatestAudioResult(profiles.Current()) : null) != null;
            bool played = safely(() => runs?.Recent(1)) is { Count: > 0 };
            bool following = safely(() => plans?.IsAvailable == true ? plans.Active : null) != null;

            var steps = new[]
            {
                new Home.StartStep("Your offset", "Tap along to a beat for a minute. Offbeat works out the offset to set in osu!, and judges drills with it.",
                    "Find your offset", "Offset", measured),
                new Home.StartStep("A first drill", "Pick a stream at a tempo you can hold, and see where your taps land.", "Play a drill", "Drills", played),
                new Home.StartStep("A plan to follow", "A few weeks of sessions that build up, with the next one waiting here.", "Pick a plan", "Training", following),
            };
            bool starting = Home.GettingStarted.ShouldShow(steps, database);

            GettingStarted = null;
            checklist.Clear();
            if (starting)
            {
                checklist.Child = GettingStarted = new Home.GettingStarted(steps, database, d => shell?.NavigateTo(d));
                GettingStarted.Hidden += () => Schedule(showOverview);
            }

            // An empty slot would still be spaced in the flow: hide it with nothing in it.
            checklist.Alpha = starting ? 1 : 0;

            // While getting started, a part with nothing in it yet is left to the checklist, not offered twice (and left
            // out, not hidden: an empty slot would still take its place in the grid).
            overview.Children = new (bool Show, Func<Drawable> Make)[]
            {
                (!starting || measured, offsetSection),
                (!starting || following, planSection),
                (!starting || played, practiceSection),
                (!starting || played, lastDrillSection),
            }.Where(p => p.Show).Select(p => p.Make()).ToArray();
        }

        /// <summary>The first-run checklist, while there's something left on it (for tests).</summary>
        public Home.GettingStarted? GettingStarted { get; private set; }

        private FillFlowContainer offsetSection()
        {
            var latest = safely(() => profiles?.IsAvailable == true ? profiles.LatestAudioResult(profiles.Current()) : null);

            if (latest == null)
            {
                return section("Your offset",
                    new Paragraph { Width = column_width, Text = "Tap along to a beat for a minute to find the offset to set in osu!." },
                    go("Find your offset", "Offset", primary: true));
            }

            bool reliable = OffsetRecommendation.IsReliable(latest.MeanNanos, 60e9 / latest.Bpm);
            string when = TimeZoneInfo.ConvertTime(latest.CreatedAt, Zone).ToString("d MMM", invariant);
            string where = latest.Device?.Name is string device ? $" on {device}" : string.Empty;

            return section("Your offset",
                new SpriteText
                {
                    Text = reliable ? $"{signed(latest.RecommendedStable)} ms" : "Not reliable",
                    Font = OffbeatFont.Mono(OffbeatFont.TITLE, FontWeight.Medium),
                    Colour = reliable ? OffbeatColours.SIGNAL : OffbeatColours.HIT_50,
                },
                new Paragraph { Width = column_width, Text = $"Measured {when}{where}." },
                go("Test again", "Offset"));

            static string signed(int ms) => ms.ToString("+0;−0;0", invariant);
        }

        private FillFlowContainer planSection()
        {
            var active = safely(() => plans?.IsAvailable == true ? plans.Active : null);

            if (active == null)
            {
                return section("Training",
                    new Paragraph { Width = column_width, Text = "Follow a plan and the next session waits for you here." },
                    go("Pick a plan", "Training"));
            }

            int next = safely(() => plans!.Done(active.Key)) is { Count: > 0 } done ? done.Max(d => d.SessionIndex) + 1 : 0;
            int count = active.Plan.Sessions.Count;

            if (next >= count)
            {
                return section("Training",
                    line(active.Plan.Name),
                    new Paragraph { Width = column_width, Text = "Finished. Pick another plan, or start this one over." },
                    go("Training", "Training"));
            }

            var session = active.Plan.Sessions[next];
            return section("Training",
                line(active.Plan.Name),
                new Paragraph
                {
                    Width = column_width,
                    Text = $"Next: {session.Name}, session {(next + 1).ToString(invariant)} of {count.ToString(invariant)}. "
                           + $"{session.Items.Count.ToString(invariant)} {(session.Items.Count == 1 ? "drill" : "drills")}.",
                },
                go("Go to session", "Training", primary: true));
        }

        private FillFlowContainer practiceSection()
        {
            var runDays = safely(() => runs?.PlayedAt())?.Select(t => PracticeCalendar.LocalDay(t, Zone)) ?? Enumerable.Empty<DateOnly>();
            var sessionDays = safely(() => plans?.SessionsFinishedAt())?.Select(t => PracticeCalendar.LocalDay(t, Zone)) ?? Enumerable.Empty<DateOnly>();
            var calendar = new PracticeCalendar(runDays, sessionDays);
            var today = PracticeCalendar.LocalDay(Now(), Zone);
            int streak = calendar.CurrentStreak(today);
            var week = calendar.Week(today);

            return section("Practice",
                new FillFlowContainer
                {
                    AutoSizeAxes = Axes.Both,
                    Direction = FillDirection.Horizontal,
                    Spacing = new osuTK.Vector2(48, 0),
                    Children = new Drawable[]
                    {
                        new Stat("Streak") { Value = streak == 1 ? "1 day" : $"{streak.ToString(invariant)} days", Highlighted = streak > 0 },
                        new Stat("This week") { Value = $"{week.Days.ToString(invariant)} of 7 days" },
                    },
                },
                new Paragraph
                {
                    Width = column_width,
                    Text = streak > 0 && !calendar.PractisedOn(today) ? "Play a drill today to keep your streak going." : string.Empty,
                },
                go("Progress", "Progress"));
        }

        private FillFlowContainer lastDrillSection()
        {
            var last = safely(() => runs?.Recent(1) is { Count: > 0 } recent ? recent[0] : null);

            if (last == null)
            {
                return section("Drills",
                    new Paragraph { Width = column_width, Text = "Streams, bursts, speed tests and more, at the tempo you choose." },
                    go("Play a drill", "Drills"));
            }

            string result = last.Summary.Completed ? DrillResults.HeadlineFor(last.Spec, last.Summary) : "Stopped early";
            return section("Last drill",
                line(last.Spec.Describe()),
                new Paragraph { Width = column_width, Text = $"{result}, {TimeZoneInfo.ConvertTime(last.CreatedAt, Zone).ToString("d MMM", invariant)}." },
                go("Drills", "Drills"));
        }

        private static FillFlowContainer section(string title, params Drawable[] content) => new FillFlowContainer
        {
            Width = column_width,
            AutoSizeAxes = Axes.Y,
            Direction = FillDirection.Vertical,
            Spacing = new osuTK.Vector2(0, 12),
            Children = new Drawable[]
            {
                new SpriteText { Text = title, Font = OffbeatFont.Sans(OffbeatFont.LABEL), Colour = OffbeatColours.MUTED },
            }.Concat(content).ToArray(),
        };

        private static SpriteText line(string text) => new SpriteText
        {
            Text = text,
            Font = OffbeatFont.Sans(OffbeatFont.LEAD, FontWeight.Medium),
            Colour = OffbeatColours.PAPER,
            Truncate = true,
            MaxWidth = column_width,
        };

        private OffbeatButton go(string text, string destination, bool primary = false) =>
            new OffbeatButton(text, () => shell?.NavigateTo(destination), primary) { Margin = new MarginPadding { Top = 4 } };

        private static T? safely<T>(Func<T?> read)
            where T : class
        {
            try
            {
                return read();
            }
            catch (Exception e) when (e is Microsoft.Data.Sqlite.SqliteException or InvalidOperationException or ArgumentException or FormatException)
            {
                // Home is a summary: a part that can't be read is left out, not worth failing over.
                Logger.Error(e, "Couldn't read part of the home screen.");
                return null;
            }
        }

        private (bool Precise, int AudioState, int SampleRate) shownState = (false, -1, 0);

        protected override void Update()
        {
            base.Update();

            // With nothing to act on, the notices take no room (a present but empty flow would still be spaced).
            bool anyNotice = false;
            foreach (var notice in notices)
                anyNotice |= notice.Alpha > 0;
            notices.Alpha = anyNotice ? 1 : 0;

            var current = metronome.Metronome;
            var state = (timedInput.IsPrecise, current == null ? 0 : current.IsReady ? 2 : 1, current?.SampleRate ?? 0);

            // Only format when something changed: no garbage every frame.
            if (state == shownState)
                return;

            shownState = state;
            string audio = state.Item2 switch
            {
                0 => "unavailable",
                1 => "starting",
                _ => $"locked at {(state.Item3 / 1000.0).ToString("0.#", invariant)} kHz",
            };
            status.Text = $"Input: {(state.IsPrecise ? "precise" : "standard (no raw input)")}. Audio clock: {audio}.";
        }
    }
}
