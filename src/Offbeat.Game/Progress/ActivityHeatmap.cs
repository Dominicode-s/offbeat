using System;
using System.Globalization;
using System.Linq;
using Offbeat.Core.Training;
using Offbeat.Game.Graphics;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Graphics.Shapes;
using osu.Framework.Graphics.Sprites;
using osu.Framework.Input.Events;
using osuTK;
using osuTK.Graphics;

namespace Offbeat.Game.Progress
{
    /// <summary>
    /// Runs per day over recent weeks, a column a week (Monday at the top), shaded from none to many in one colour.
    /// Hovering a day shows its date and count.
    /// </summary>
    public partial class ActivityHeatmap : CompositeDrawable
    {
        public const int CELL = 12;
        public const int GAP = 2;
        private const int label_width = 36;

        /// <summary>Lower bounds of each shade: none, 1–2 runs, 3–5, 6–9, 10 or more.</summary>
        public static readonly int[] LEVELS = { 0, 1, 3, 6, 10 };

        private static readonly CultureInfo invariant = CultureInfo.InvariantCulture;

        private readonly PracticeCalendar calendar;
        private readonly DateOnly today;
        private readonly int weeks;
        private readonly SpriteText readout;

        /// <summary>The first day shown (a Monday).</summary>
        public DateOnly First { get; }

        /// <summary>What the readout says (for tests).</summary>
        public string Readout => readout.Text.ToString();

        public ActivityHeatmap(PracticeCalendar calendar, DateOnly today, int weeks = 26)
        {
            this.calendar = calendar ?? throw new ArgumentNullException(nameof(calendar));
            this.today = today;
            this.weeks = weeks;
            First = PracticeCalendar.MondayOf(today).AddDays(-7 * (weeks - 1));
            AutoSizeAxes = Axes.Both;

            var grid = new Container { AutoSizeAxes = Axes.Both, X = label_width, Y = 20 };
            var months = new Container { AutoSizeAxes = Axes.Both, X = label_width };

            for (int w = 0; w < weeks; w++)
            {
                var monday = First.AddDays(7 * w);
                // A label where each month starts; the first column's only if its month lasts long enough not to collide.
                bool monthStarts = w == 0 ? monday.AddDays(14).Month == monday.Month : monday.Month != monday.AddDays(-7).Month;
                if (monthStarts)
                {
                    months.Add(new SpriteText
                    {
                        X = w * (CELL + GAP),
                        Text = monday.ToString("MMM", invariant),
                        Font = OffbeatFont.Sans(OffbeatFont.LABEL),
                        Colour = OffbeatColours.MUTED,
                    });
                }

                for (int d = 0; d < 7; d++)
                {
                    var day = monday.AddDays(d);
                    if (day > today)
                        continue;
                    grid.Add(new Day(this, day, calendar.RunsOn(day)) { Position = new Vector2(w * (CELL + GAP), d * (CELL + GAP)) });
                }
            }

            var dayLabels = new Container { AutoSizeAxes = Axes.Both, Y = 20 };
            foreach (var (row, name) in new[] { (0, "Mon"), (2, "Wed"), (4, "Fri") })
            {
                dayLabels.Add(new SpriteText
                {
                    Y = row * (CELL + GAP) - 2,
                    Text = name,
                    Font = OffbeatFont.Sans(OffbeatFont.LABEL),
                    Colour = OffbeatColours.MUTED,
                });
            }

            var legend = new FillFlowContainer
            {
                AutoSizeAxes = Axes.Both,
                Direction = FillDirection.Horizontal,
                Spacing = new Vector2(GAP, 0),
            };
            legend.Add(new SpriteText { Text = "None ", Font = OffbeatFont.Sans(OffbeatFont.LABEL), Colour = OffbeatColours.MUTED });
            for (int level = 0; level < LEVELS.Length; level++)
                legend.Add(new Box { Size = new Vector2(CELL), Colour = Shade(level), Anchor = Anchor.CentreLeft, Origin = Anchor.CentreLeft });
            legend.Add(new SpriteText { Text = " 10+ runs a day", Font = OffbeatFont.Sans(OffbeatFont.LABEL), Colour = OffbeatColours.MUTED });

            InternalChild = new FillFlowContainer
            {
                AutoSizeAxes = Axes.Both,
                Direction = FillDirection.Vertical,
                Spacing = new Vector2(0, 12),
                Children = new Drawable[]
                {
                    new Container { AutoSizeAxes = Axes.Both, Children = new Drawable[] { months, dayLabels, grid } },
                    new FillFlowContainer
                    {
                        AutoSizeAxes = Axes.Both,
                        Direction = FillDirection.Horizontal,
                        Spacing = new Vector2(32, 0),
                        X = label_width,
                        Children = new Drawable[]
                        {
                            readout = new SpriteText { Font = OffbeatFont.Sans(OffbeatFont.BODY), Colour = OffbeatColours.PAPER },
                            legend,
                        },
                    },
                },
            };

            ShowTotal();
        }

        /// <summary>Which shade a day with <paramref name="runs"/> gets (0 for none).</summary>
        public static int LevelOf(int runs) => Array.FindLastIndex(LEVELS, l => runs >= l);

        /// <summary>One hue, from the rule colour (none) to the accent (most).</summary>
        public static Color4 Shade(int level)
        {
            float t = Math.Clamp(level, 0, LEVELS.Length - 1) / (float)(LEVELS.Length - 1);
            Color4 from = OffbeatColours.RULE, to = OffbeatColours.SIGNAL;
            return new Color4(from.R + (to.R - from.R) * t, from.G + (to.G - from.G) * t, from.B + (to.B - from.B) * t, 1);
        }

        private DateOnly? inspected;

        /// <summary>Shows a day's date and runs.</summary>
        public void Inspect(DateOnly day)
        {
            inspected = day;
            int runs = calendar.RunsOn(day);
            readout.Text = $"{day.ToString("ddd d MMM yyyy", invariant)} · {(runs == 0 ? "no runs" : runs == 1 ? "1 run" : runs.ToString(invariant) + " runs")}";
        }

        /// <summary>Shows the total over the weeks shown.</summary>
        public void ShowTotal()
        {
            inspected = null;
            int total = Enumerable.Range(0, today.DayNumber - First.DayNumber + 1).Sum(d => calendar.RunsOn(First.AddDays(d)));
            readout.Text = $"{total.ToString(invariant)} {(total == 1 ? "run" : "runs")} in the last {weeks.ToString(invariant)} weeks";
        }

        private partial class Day : CompositeDrawable
        {
            private readonly ActivityHeatmap map;
            private readonly DateOnly day;

            public Day(ActivityHeatmap map, DateOnly day, int runs)
            {
                this.map = map;
                this.day = day;
                Size = new Vector2(CELL);
                Masking = true;
                CornerRadius = 2;
                InternalChild = new Box { RelativeSizeAxes = Axes.Both, Colour = Shade(LevelOf(runs)) };
            }

            protected override bool OnHover(HoverEvent e)
            {
                map.Inspect(day);
                BorderThickness = 1.5f;
                BorderColour = OffbeatColours.PAPER;
                return true;
            }

            protected override void OnHoverLost(HoverLostEvent e)
            {
                BorderThickness = 0;

                // Moving straight onto the next day can hover it before this one's left: only reset if still showing this.
                if (map.inspected == day)
                    map.ShowTotal();
            }
        }
    }
}
