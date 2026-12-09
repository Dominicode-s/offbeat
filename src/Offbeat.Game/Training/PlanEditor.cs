using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Offbeat.Core.Drills;
using Offbeat.Core.Training;
using Offbeat.Game.Drills;
using Offbeat.Game.Graphics;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Graphics.Sprites;

namespace Offbeat.Game.Training
{
    /// <summary>
    /// Makes or changes a plan: its name, its sessions in order, and each session's drills with their sets and targets
    /// (drills chosen with the drill library).
    /// </summary>
    public partial class PlanEditor : CompositeDrawable
    {
        private static readonly (double Value, string Label)[] ur_targets = { (0, "None"), (100, "100"), (120, "120"), (150, "150"), (180, "180") };
        private static readonly (double Value, string Label)[] accuracy_targets = { (0, "None"), (0.9, "90%"), (0.95, "95%"), (0.97, "97%"), (0.99, "99%") };

        private readonly List<(string Name, List<PlanItem> Items)> sessions = new List<(string, List<PlanItem>)>();
        private int selected;

        private OffbeatTextBox name = null!, description = null!;
        private FillFlowContainer sessionList = null!, itemList = null!;
        private SpriteText sessionHeading = null!, problem = null!;
        private DrillEditor drill = null!;
        private Maps.MapPicker mapPicker = null!;
        private NumberStepper sets = null!;
        private Choice<double> urTarget = null!, accuracyTarget = null!;

        /// <param name="plan">A plan to start from (to change it, or as a template), or null for a blank one.</param>
        public PlanEditor(TrainingPlan? plan = null)
        {
            if (plan != null)
            {
                foreach (var session in plan.Sessions)
                    sessions.Add((session.Name, session.Items.ToList()));
            }
            else
            {
                sessions.Add(("Session 1", new List<PlanItem>()));
            }

            Initial = plan;
        }

        public TrainingPlan? Initial { get; }

        /// <summary>Raised with the plan when the player saves it (checked first).</summary>
        public event Action<TrainingPlan>? Saved;

        /// <summary>Raised when the player gives up on it.</summary>
        public event Action? Cancelled;

        /// <summary>Why it can't be saved yet, if it can't.</summary>
        public string? Problem { get; private set; }

        [osu.Framework.Allocation.BackgroundDependencyLoader]
        private void load()
        {
            RelativeSizeAxes = Axes.X;
            AutoSizeAxes = Axes.Y;

            InternalChild = new FillFlowContainer
            {
                RelativeSizeAxes = Axes.X,
                AutoSizeAxes = Axes.Y,
                Direction = FillDirection.Vertical,
                Spacing = new osuTK.Vector2(0, 28),
                Children = new Drawable[]
                {
                    Field.Group(
                        Field.Row("Name", name = new OffbeatTextBox { Width = 360, PlaceholderText = "Plan name", Text = Initial?.Name ?? string.Empty }),
                        Field.Row("About", description = new OffbeatTextBox { Width = 480, PlaceholderText = "What it's for (optional)", Text = Initial?.Description ?? string.Empty })),
                    section("Sessions", new FillFlowContainer
                    {
                        RelativeSizeAxes = Axes.X,
                        AutoSizeAxes = Axes.Y,
                        Direction = FillDirection.Vertical,
                        Spacing = new osuTK.Vector2(0, 12),
                        Children = new Drawable[]
                        {
                            sessionList = new FillFlowContainer { Width = Paragraph.MEASURE, AutoSizeAxes = Axes.Y, Direction = FillDirection.Vertical },
                            new FillFlowContainer
                            {
                                AutoSizeAxes = Axes.Both,
                                Direction = FillDirection.Horizontal,
                                Spacing = new osuTK.Vector2(8, 0),
                                Children = new Drawable[]
                                {
                                    new OffbeatButton("Add a session", addSession),
                                    new OffbeatButton("Copy this session", copySession),
                                    new OffbeatButton("Remove this session", removeSession),
                                },
                            },
                        },
                    }),
                    sessionHeading = new SpriteText { Font = OffbeatFont.Sans(OffbeatFont.LEAD, FontWeight.Medium), Colour = OffbeatColours.PAPER },
                    itemList = new FillFlowContainer { RelativeSizeAxes = Axes.X, AutoSizeAxes = Axes.Y, Direction = FillDirection.Vertical, Spacing = new osuTK.Vector2(0, 8) },
                    section("Add a drill", new FillFlowContainer
                    {
                        RelativeSizeAxes = Axes.X,
                        AutoSizeAxes = Axes.Y,
                        Direction = FillDirection.Vertical,
                        Spacing = new osuTK.Vector2(0, 20),
                        Children = new Drawable[]
                        {
                            drill = new DrillEditor { ShowSaving = false, SourcePicker = mapPicker = new Maps.MapPicker(Maps.MapLibrary.StableSongsFolder()) },
                            Field.Group(
                                Field.Row("Sets", sets = new NumberStepper(1, 1, TrainingPlan.MAX_SETS, 1)),
                                Field.Row("UR at most", urTarget = new Choice<double>(ur_targets, 0)),
                                Field.Row("Accuracy at least", accuracyTarget = new Choice<double>(accuracy_targets, 0)),
                                Field.Row(string.Empty, new OffbeatButton("Add to this session", addItem))),
                        },
                    }),
                    new FillFlowContainer
                    {
                        AutoSizeAxes = Axes.Both,
                        Direction = FillDirection.Horizontal,
                        Spacing = new osuTK.Vector2(8, 0),
                        Children = new Drawable[]
                        {
                            new OffbeatButton("Save the plan", () => Save(), primary: true),
                            new OffbeatButton("Cancel", () => Cancelled?.Invoke()),
                        },
                    },
                    problem = new SpriteText { Font = OffbeatFont.Sans(OffbeatFont.BODY), Colour = OffbeatColours.HIT_50 },
                },
            };

            mapPicker.Chosen += section => drill.Load(section);
            show();
        }

        /// <summary>Opens a dropped beatmap in the drill being added, as a Map drill.</summary>
        public void OpenMap(string path)
        {
            if (drill.Spec is not MapSectionDrill)
                drill.Load(new MapSectionDrill());
            _ = mapPicker.Open(path);
        }

        /// <summary>The plan as it stands.</summary>
        public TrainingPlan Plan => new TrainingPlan(name.Text.Trim(), description.Text.Trim(),
            sessions.Select(s => new PlanSession(s.Name, s.Items.ToArray())).ToArray());

        /// <summary>Adds the drill as set up to the selected session (for tests, and the button).</summary>
        public string? AddItem(int setCount, PlanTarget? target)
        {
            string? refusal = drill.Problem
                              ?? (sessions[selected].Items.Count >= TrainingPlan.MAX_ITEMS ? $"A session has at most {TrainingPlan.MAX_ITEMS} drills." : null)
                              ?? (sessions.Sum(s => s.Items.Count) >= TrainingPlan.MAX_TOTAL_ITEMS ? $"A plan has at most {TrainingPlan.MAX_TOTAL_ITEMS} drills in all." : null);
            if (refusal != null)
            {
                problem.Text = refusal;
                return refusal;
            }

            // A speed test is scored on taps per second, so accuracy and UR targets don't apply.
            sessions[selected].Items.Add(new PlanItem(drill.Spec, setCount, drill.Spec is SpeedTestDrill ? null : target));
            problem.Text = string.Empty;
            show();
            return null;
        }

        /// <summary>Checks the plan and, if it's fine, raises <see cref="Saved"/>.</summary>
        public string? Save()
        {
            var plan = Plan;
            try
            {
                plan.Validate();
            }
            catch (ArgumentException e)
            {
                Problem = e.Message.Split(" (Parameter")[0];
                problem.Text = Problem;
                return Problem;
            }

            Problem = null;
            problem.Text = string.Empty;
            Saved?.Invoke(plan);
            return null;
        }

        /// <summary>Shows any reason saving failed (e.g. the name's taken).</summary>
        public void ShowProblem(string message) => problem.Text = message;

        private void addItem()
        {
            PlanTarget? target = urTarget.Current > 0 || accuracyTarget.Current > 0
                ? new PlanTarget(urTarget.Current > 0 ? urTarget.Current : null, accuracyTarget.Current > 0 ? accuracyTarget.Current : null)
                : null;
            AddItem((int)sets.Current, target);
        }

        private void addSession()
        {
            if (sessions.Count >= TrainingPlan.MAX_SESSIONS)
                return;
            sessions.Add(($"Session {sessions.Count + 1}", new List<PlanItem>()));
            selected = sessions.Count - 1;
            show();
        }

        private void copySession()
        {
            if (sessions.Count >= TrainingPlan.MAX_SESSIONS)
                return;
            sessions.Insert(selected + 1, ($"Session {sessions.Count + 1}", sessions[selected].Items.ToList()));
            renumber();
            selected++;
            show();
        }

        private void removeSession()
        {
            if (sessions.Count == 1)
            {
                sessions[0].Items.Clear();
            }
            else
            {
                sessions.RemoveAt(selected);
                selected = Math.Min(selected, sessions.Count - 1);
                renumber();
            }

            show();
        }

        /// <summary>Default session names follow their order; ones the plan came with keep theirs.</summary>
        private void renumber()
        {
            for (int i = 0; i < sessions.Count; i++)
            {
                if (System.Text.RegularExpressions.Regex.IsMatch(sessions[i].Name, @"^Session \d+$"))
                    sessions[i] = ($"Session {(i + 1).ToString(CultureInfo.InvariantCulture)}", sessions[i].Items);
            }
        }

        private void show()
        {
            sessionList.Clear();
            for (int i = 0; i < sessions.Count; i++)
            {
                int index = i;
                sessionList.Add(new ListRow(sessions[i].Name, () =>
                {
                    selected = index;
                    show();
                })
                {
                    Selected = i == selected,
                });
            }

            var session = sessions[selected];
            sessionHeading.Text = $"{session.Name}: {session.Items.Count} {(session.Items.Count == 1 ? "drill" : "drills")}";

            itemList.Clear();
            itemList.Alpha = session.Items.Count > 0 ? 1 : 0; // nothing to list: no gap for it
            for (int i = 0; i < session.Items.Count; i++)
            {
                int index = i;
                var item = session.Items[i];
                itemList.Add(new FillFlowContainer
                {
                    AutoSizeAxes = Axes.Both,
                    Direction = FillDirection.Horizontal,
                    Spacing = new osuTK.Vector2(12, 0),
                    Children = new Drawable[]
                    {
                        new SpriteText
                        {
                            Text = $"{i + 1}. {item.Drill.Describe()} × {item.Sets}" + (item.Target is PlanTarget t ? $" · {t.Describe()}" : string.Empty),
                            Font = OffbeatFont.Sans(OffbeatFont.BODY),
                            Colour = OffbeatColours.PAPER,
                            Anchor = Anchor.CentreLeft,
                            Origin = Anchor.CentreLeft,
                        },
                        new OffbeatButton("Remove", () =>
                        {
                            session.Items.RemoveAt(index);
                            show();
                        }),
                    },
                });
            }
        }

        /// <summary>A part of the editor under its heading (a heading, not a field label: the fields inside have their own).</summary>
        private static FillFlowContainer section(string heading, Drawable content) => new FillFlowContainer
        {
            RelativeSizeAxes = Axes.X,
            AutoSizeAxes = Axes.Y,
            Direction = FillDirection.Vertical,
            Spacing = new osuTK.Vector2(0, 12),
            Children = new[]
            {
                new SpriteText { Text = heading, Font = OffbeatFont.Sans(OffbeatFont.LEAD, FontWeight.Medium), Colour = OffbeatColours.PAPER },
                content,
            },
        };
    }
}
