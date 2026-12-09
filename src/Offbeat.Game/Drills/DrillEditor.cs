using System;
using System.Collections.Generic;
using System.Linq;
using Offbeat.Core.Drills;
using Offbeat.Game.Graphics;
using Offbeat.Game.Store;
using osu.Framework.Allocation;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Graphics.Sprites;
using osu.Framework.Logging;

namespace Offbeat.Game.Drills
{
    /// <summary>
    /// The drill library: choose a type, start from a ready-made or saved preset, change its settings, save your own.
    /// </summary>
    public partial class DrillEditor : CompositeDrawable
    {
        [Resolved(CanBeNull = true)]
        private PresetStore? presets { get; set; }

        private Choice<int> type = null!;
        private SpriteText explanation = null!, description = null!, problem = null!, saveMessage = null!;
        private FillFlowContainer presetRow = null!, parameters = null!, saving = null!, descriptionGroup = null!, presetsField = null!;
        private Container sourceSlot = null!;
        private OffbeatTextBox presetName = null!;
        private OffbeatButton saveButton = null!, deleteButton = null!;
        private DrillPreset? loadedPreset;
        private readonly List<(NumberParameter Parameter, NumberStepper Stepper)> steppers = new List<(NumberParameter, NumberStepper)>();

        /// <summary>Names a spec's properties (as validation messages use them) as the library labels them.</summary>
        private static readonly Dictionary<string, string> labels = new Dictionary<string, string>
        {
            ["Bpm"] = "Tempo",
            ["StartBpm"] = "Starting tempo",
            ["EndBpm"] = "Ending tempo",
            ["Notes"] = "Notes",
            ["BurstSize"] = "Burst size",
            ["SizeVariation"] = "Size varies by",
            ["GapQuarters"] = "Rest between",
            ["Bursts"] = "Bursts",
            ["Seconds"] = "Length",
            ["Taps"] = "Taps",
            ["Beats"] = "Beats",
            ["Snaps"] = "Snaps",
            ["StepBpm"] = "Faster by",
            ["NotesPerSet"] = "Notes a set",
            ["MaxUnstableRate"] = "UR limit",
            ["MaxSets"] = "Most sets",
        };

        /// <summary>The drill as set (its seed is 0: each play gets its own).</summary>
        public DrillSpec Spec { get; private set; } = DrillCatalogue.TYPES[0].Default;

        /// <summary>Whether to offer saving presets (off when the editor is part of something else, like the plan editor).</summary>
        public bool ShowSaving { get; init; } = true;

        /// <summary>
        /// Whether to show the drill's one-line description and any problem under the settings (off when the screen shows
        /// them itself, next to its Start button).
        /// </summary>
        public bool ShowDescription { get; init; } = true;

        /// <summary>
        /// Where the source of a chosen drill (<see cref="DrillType.IsChosen"/>: a map) is picked, shown under the type's
        /// explanation while that type is set up.
        /// </summary>
        public Drawable? SourcePicker { get; init; }

        /// <summary>Why the drill as set can't be played, or null if it can.</summary>
        public string? Problem { get; private set; }

        /// <summary>Raised whenever the drill changes.</summary>
        public event Action<DrillSpec>? Changed;

        [BackgroundDependencyLoader]
        private void load()
        {
            RelativeSizeAxes = Axes.X;
            AutoSizeAxes = Axes.Y;

            InternalChild = new FillFlowContainer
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
                        Direction = FillDirection.Vertical,
                        Spacing = new osuTK.Vector2(0, 12),
                        Children = new Drawable[]
                        {
                            type = new Choice<int>(DrillCatalogue.TYPES.Select((t, i) => (i, t.Name)), 0),
                            explanation = new SpriteText { Font = OffbeatFont.Sans(OffbeatFont.BODY), Colour = OffbeatColours.MUTED },
                        },
                    },
                    // Where a chosen drill's source is picked (a map), shown only for those types.
                    sourceSlot = new Container { AutoSizeAxes = Axes.Both, Alpha = 0, Child = SourcePicker ?? Empty() },
                    Field.Group(
                        presetsField = Field.Row("Presets", presetRow = new FillFlowContainer
                        {
                            AutoSizeAxes = Axes.Both,
                            Direction = FillDirection.Horizontal,
                            Spacing = new osuTK.Vector2(8, 0),
                        }),
                        parameters = new FillFlowContainer
                        {
                            AutoSizeAxes = Axes.Both,
                            Direction = FillDirection.Vertical,
                            Spacing = new osuTK.Vector2(0, Field.ROW_SPACING),
                        },
                        saving = Field.Row("Save as", new FillFlowContainer
                        {
                            AutoSizeAxes = Axes.Both,
                            Direction = FillDirection.Horizontal,
                            Spacing = new osuTK.Vector2(8, 0),
                            Children = new Drawable[]
                            {
                                presetName = new OffbeatTextBox { Width = 240, PlaceholderText = "Preset name" },
                                saveButton = new OffbeatButton("Save preset", () => SavePreset(presetName.Text)),
                                deleteButton = new OffbeatButton("Delete preset", () => DeleteLoadedPreset()) { Alpha = 0 },
                                saveMessage = new SpriteText
                                {
                                    Anchor = Anchor.CentreLeft,
                                    Origin = Anchor.CentreLeft,
                                    Font = OffbeatFont.Sans(OffbeatFont.BODY),
                                    Colour = OffbeatColours.MUTED,
                                },
                            },
                        })),
                    descriptionGroup = new FillFlowContainer
                    {
                        AutoSizeAxes = Axes.Both,
                        Direction = FillDirection.Vertical,
                        Spacing = new osuTK.Vector2(0, 4),
                        Children = new Drawable[]
                        {
                            description = new SpriteText { Font = OffbeatFont.Sans(OffbeatFont.LEAD), Colour = OffbeatColours.PAPER },
                            problem = new SpriteText { Font = OffbeatFont.Sans(OffbeatFont.BODY), Colour = OffbeatColours.HIT_50 },
                        },
                    },
                },
            };

            if (!ShowDescription)
                descriptionGroup.Hide();

            if (presets?.IsAvailable != true || !ShowSaving)
                saving.Hide();

            type.Changed += onTypeChanged;
            presetName.OnCommit += (_, _) => SavePreset(presetName.Text);
            setSpec(Spec, rebuild: true);
        }

        /// <summary>Shows <paramref name="spec"/> for editing (e.g. a run from history).</summary>
        public void Load(DrillSpec spec)
        {
            ArgumentNullException.ThrowIfNull(spec);
            showLoaded(null); // whatever's loaded now isn't a saved preset
            setSpec(spec, rebuild: true);
        }

        /// <summary>Saves the drill as set under <paramref name="name"/>.</summary>
        /// <returns>Null if saved, or why not.</returns>
        public string? SavePreset(string name)
        {
            if (presets == null)
                return "Presets aren't available.";

            try
            {
                var saved = presets.Save(name, Spec);
                saveMessage.Text = $"Saved \"{saved.Name}\".";
                presetName.Text = string.Empty;
                rebuildPresets();
                showLoaded(saved);
                return null;
            }
            catch (ArgumentException e)
            {
                saveMessage.Text = e.Message.Split(" (Parameter")[0];
                return saveMessage.Text.ToString();
            }
            catch (Exception e) when (e is Microsoft.Data.Sqlite.SqliteException or InvalidOperationException)
            {
                Logger.Error(e, "Couldn't save a drill preset.");
                saveMessage.Text = "Couldn't save the preset.";
                return saveMessage.Text.ToString();
            }
        }

        /// <summary>The player's own preset last loaded, which "Delete preset" removes.</summary>
        public DrillPreset? LoadedPreset => loadedPreset;

        /// <summary>Deletes the loaded preset of the player's own.</summary>
        public void DeleteLoadedPreset()
        {
            if (loadedPreset == null || presets == null)
                return;

            try
            {
                presets.Delete(loadedPreset);
                saveMessage.Text = $"Deleted \"{loadedPreset.Name}\".";
            }
            catch (Exception e) when (e is Microsoft.Data.Sqlite.SqliteException or InvalidOperationException)
            {
                Logger.Error(e, "Couldn't delete a drill preset.");
                saveMessage.Text = "Couldn't delete the preset.";
            }

            showLoaded(null);
            rebuildPresets();
        }

        private void showLoaded(DrillPreset? preset)
        {
            loadedPreset = preset;
            deleteButton.Alpha = preset == null ? 0 : 1;
            deleteButton.Text = preset == null ? "Delete preset" : $"Delete \"{preset.Name}\"";
        }

        private void setSpec(DrillSpec spec, bool rebuild)
        {
            var drillType = DrillCatalogue.TypeOf(spec);
            Spec = spec with { Seed = 0 };

            if (rebuild)
            {
                int index = DrillCatalogue.TYPES.ToList().IndexOf(drillType);
                if (type.Current != index)
                {
                    // Changing the choice raises Changed, which would load the default: set it without that.
                    type.Changed -= onTypeChanged;
                    type.Current = index;
                    type.Changed += onTypeChanged;
                }

                explanation.Text = drillType.Explanation;
                sourceSlot.Alpha = drillType.IsChosen ? 1 : 0;
                buildParameters(drillType);
                rebuildPresets();
            }

            try
            {
                Spec.Validate();
                Problem = null;
            }
            catch (ArgumentException e)
            {
                // "SizeVariation must be…" → "“Size varies by” must be…": the player knows the setting by its label.
                string message = e.Message.Split(" (Parameter")[0];
                if (e.ParamName != null && labels.TryGetValue(e.ParamName, out string? label) && message.StartsWith(e.ParamName, StringComparison.Ordinal))
                    message = $"“{label}”{message[e.ParamName.Length..]}";
                Problem = message;
            }

            description.Text = Spec.Describe();
            problem.Text = Problem ?? string.Empty;
            saveButton.Alpha = Problem == null ? 1 : 0.4f;
            Changed?.Invoke(Spec);
        }

        private void onTypeChanged(int i)
        {
            showLoaded(null);
            setSpec(DrillCatalogue.TYPES[i].Default, rebuild: true);
        }

        private void buildParameters(DrillType drillType)
        {
            parameters.Clear();

            steppers.Clear();

            foreach (var parameter in drillType.Parameters)
            {
                if (parameter.Shown?.Invoke(Spec) == false)
                    continue;

                Drawable control;

                switch (parameter)
                {
                    case NumberParameter n:
                        var stepper = new NumberStepper(n.Get(Spec), n.Min, n.Max, n.Step, n.Unit);
                        stepper.Changed += v =>
                        {
                            setSpec(n.Set(Spec, v), rebuild: false);

                            // One setting can move another (a smaller burst limits its variation): keep every stepper showing the spec.
                            if (steppers.Any(x => x.Stepper.Current != Math.Clamp(x.Parameter.Get(Spec), x.Parameter.Min, x.Parameter.Max)))
                                Schedule(() => buildParameters(drillType));
                        };
                        steppers.Add((n, stepper));
                        control = stepper;
                        break;

                    case OptionParameter o:
                        var choice = new Choice<int>(o.Options, o.Get(Spec));
                        choice.Changed += v =>
                        {
                            setSpec(o.Set(Spec, v), rebuild: false);

                            // An option can change what other settings mean (e.g. a speed test's length): show them afresh.
                            Schedule(() => buildParameters(drillType));
                        };
                        control = choice;
                        break;

                    default:
                        continue;
                }

                parameters.Add(Field.Row(parameter.Label, control));
            }
        }

        private void rebuildPresets()
        {
            var drillType = DrillCatalogue.TypeOf(Spec);
            var all = new List<(string Name, DrillSpec Spec)>(drillType.Presets);
            var saved = new List<DrillPreset>();

            try
            {
                if (presets != null)
                    saved.AddRange(presets.All().Where(p => p.Spec.GetType() == Spec.GetType()));
                all.AddRange(saved.Select(p => (p.Name, p.Spec)));
            }
            catch (Exception e) when (e is Microsoft.Data.Sqlite.SqliteException or InvalidOperationException)
            {
                Logger.Error(e, "Couldn't read drill presets.");
            }

            presetRow.Clear();

            // A type with none (a map, before any are saved) shows no empty row.
            presetsField.Alpha = all.Count > 0 ? 1 : 0;
            foreach (var (name, spec) in all)
            {
                var chosen = spec;
                var mine = saved.FirstOrDefault(p => p.Name == name && p.Spec == spec);
                presetRow.Add(new OffbeatButton(name, () =>
                {
                    setSpec(chosen, rebuild: true);
                    showLoaded(mine);
                }));
            }
        }
    }
}
