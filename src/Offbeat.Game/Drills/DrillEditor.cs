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
        private const float label_width = 160;

        [Resolved(CanBeNull = true)]
        private PresetStore? presets { get; set; }

        private Choice<int> type = null!;
        private SpriteText explanation = null!, description = null!, problem = null!, saveMessage = null!;
        private FillFlowContainer presetRow = null!, parameters = null!, saving = null!;
        private OffbeatTextBox presetName = null!;
        private OffbeatButton saveButton = null!;

        /// <summary>The drill as set (its seed is 0: each play gets its own).</summary>
        public DrillSpec Spec { get; private set; } = DrillCatalogue.TYPES[0].Default;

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
                Spacing = new osuTK.Vector2(0, 20),
                Children = new Drawable[]
                {
                    new FillFlowContainer
                    {
                        AutoSizeAxes = Axes.Both,
                        Direction = FillDirection.Vertical,
                        Spacing = new osuTK.Vector2(0, 8),
                        Children = new Drawable[]
                        {
                            type = new Choice<int>(DrillCatalogue.TYPES.Select((t, i) => (i, t.Name)), 0),
                            explanation = new SpriteText { Font = OffbeatFont.Sans(OffbeatFont.BODY), Colour = OffbeatColours.MUTED },
                        },
                    },
                    row("Presets", presetRow = new FillFlowContainer
                    {
                        AutoSizeAxes = Axes.Both,
                        Direction = FillDirection.Horizontal,
                        Spacing = new osuTK.Vector2(4, 0),
                        Margin = new MarginPadding { Left = -16 },
                    }),
                    parameters = new FillFlowContainer
                    {
                        AutoSizeAxes = Axes.Both,
                        Direction = FillDirection.Vertical,
                        Spacing = new osuTK.Vector2(0, 6),
                    },
                    new FillFlowContainer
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
                    saving = new FillFlowContainer
                    {
                        AutoSizeAxes = Axes.Both,
                        Direction = FillDirection.Horizontal,
                        Spacing = new osuTK.Vector2(12, 0),
                        Children = new Drawable[]
                        {
                            presetName = new OffbeatTextBox { Width = 240, Height = 32, PlaceholderText = "Preset name" },
                            saveButton = new OffbeatButton("Save as preset", () => SavePreset(presetName.Text)),
                            saveMessage = new SpriteText
                            {
                                Anchor = Anchor.CentreLeft,
                                Origin = Anchor.CentreLeft,
                                Font = OffbeatFont.Sans(OffbeatFont.BODY),
                                Colour = OffbeatColours.MUTED,
                            },
                        },
                    },
                },
            };

            if (presets?.IsAvailable != true)
                saving.Hide();

            type.Changed += onTypeChanged;
            presetName.OnCommit += (_, _) => SavePreset(presetName.Text);
            setSpec(Spec, rebuild: true);
        }

        /// <summary>Shows <paramref name="spec"/> for editing (e.g. a run from history).</summary>
        public void Load(DrillSpec spec)
        {
            ArgumentNullException.ThrowIfNull(spec);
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
                presets.Save(name, Spec);
                saveMessage.Text = $"Saved \"{name.Trim()}\".";
                presetName.Text = string.Empty;
                rebuildPresets();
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
                Problem = e.Message.Split(" (Parameter")[0];
            }

            description.Text = Spec.Describe();
            problem.Text = Problem ?? string.Empty;
            saveButton.Alpha = Problem == null ? 1 : 0.4f;
            Changed?.Invoke(Spec);
        }

        private void onTypeChanged(int i) => setSpec(DrillCatalogue.TYPES[i].Default, rebuild: true);

        private void buildParameters(DrillType drillType)
        {
            parameters.Clear();

            foreach (var parameter in drillType.Parameters)
            {
                Drawable control;

                switch (parameter)
                {
                    case NumberParameter n:
                        var stepper = new NumberStepper(n.Get(Spec), n.Min, n.Max, n.Step, n.Unit);
                        stepper.Changed += v => setSpec(n.Set(Spec, v), rebuild: false);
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

                parameters.Add(row(parameter.Label, control));
            }
        }

        private void rebuildPresets()
        {
            var drillType = DrillCatalogue.TypeOf(Spec);
            var all = new List<(string Name, DrillSpec Spec)>(drillType.Presets);

            try
            {
                if (presets != null)
                    all.AddRange(presets.All().Where(p => p.Spec.GetType() == Spec.GetType()).Select(p => (p.Name, p.Spec)));
            }
            catch (Exception e) when (e is Microsoft.Data.Sqlite.SqliteException or InvalidOperationException)
            {
                Logger.Error(e, "Couldn't read drill presets.");
            }

            presetRow.Clear();
            foreach (var (name, spec) in all)
            {
                var chosen = spec;
                presetRow.Add(new OffbeatButton(name, () => setSpec(chosen, rebuild: true)));
            }
        }

        private static FillFlowContainer row(string label, Drawable control) => new FillFlowContainer
        {
            AutoSizeAxes = Axes.Both,
            Direction = FillDirection.Horizontal,
            Children = new[]
            {
                new Container
                {
                    Width = label_width,
                    AutoSizeAxes = Axes.Y,
                    Anchor = Anchor.CentreLeft,
                    Origin = Anchor.CentreLeft,
                    Child = new SpriteText { Text = label, Font = OffbeatFont.Sans(OffbeatFont.BODY), Colour = OffbeatColours.MUTED },
                },
                control.With(c =>
                {
                    c.Anchor = Anchor.CentreLeft;
                    c.Origin = Anchor.CentreLeft;
                }),
            },
        };
    }
}
