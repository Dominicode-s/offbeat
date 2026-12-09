using System;
using System.Collections.Generic;
using System.Globalization;
using Offbeat.Game.Graphics;
using Offbeat.Game.Store;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Graphics.Sprites;
using osu.Framework.Logging;

namespace Offbeat.Game.Home
{
    /// <summary>One step of getting started: what to do, why, and the screen that does it.</summary>
    public sealed record StartStep(string Title, string Why, string Action, string Destination, bool Done);

    /// <summary>
    /// The first-run checklist on Home: find your offset, play a drill, follow a plan. Each step ticks itself off as it's
    /// done; the next one left is the primary action. It goes once everything's done, or when the player hides it.
    /// </summary>
    public partial class GettingStarted : CompositeDrawable
    {
        public const string HIDDEN_SETTING = "home.getting_started.hidden";

        private readonly LocalDatabase? database;

        /// <param name="steps">The steps, in order, each knowing whether it's done.</param>
        /// <param name="database">Where hiding it is remembered (null: it can't be hidden for good).</param>
        /// <param name="navigate">Opens a screen by its rail title.</param>
        public GettingStarted(IReadOnlyList<StartStep> steps, LocalDatabase? database, Action<string> navigate)
        {
            ArgumentNullException.ThrowIfNull(steps);
            ArgumentNullException.ThrowIfNull(navigate);
            this.database = database;
            Steps = steps;

            Width = Paragraph.MEASURE;
            AutoSizeAxes = Axes.Y;

            var list = new FillFlowContainer
            {
                RelativeSizeAxes = Axes.X,
                AutoSizeAxes = Axes.Y,
                Direction = FillDirection.Vertical,
                Spacing = new osuTK.Vector2(0, 16),
            };

            int next = -1;
            for (int i = 0; i < steps.Count; i++)
            {
                if (!steps[i].Done)
                {
                    next = i;
                    break;
                }
            }

            for (int i = 0; i < steps.Count; i++)
                list.Add(row(i, steps[i], i == next, navigate));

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
                        Direction = FillDirection.Horizontal,
                        Spacing = new osuTK.Vector2(16, 0),
                        Children = new Drawable[]
                        {
                            new SpriteText
                            {
                                Text = "Getting started",
                                Anchor = Anchor.CentreLeft,
                                Origin = Anchor.CentreLeft,
                                Font = OffbeatFont.Sans(OffbeatFont.LEAD, FontWeight.Medium),
                                Colour = OffbeatColours.PAPER,
                            },
                            new SpriteText
                            {
                                Text = $"{DoneCount.ToString(CultureInfo.InvariantCulture)} of {steps.Count.ToString(CultureInfo.InvariantCulture)} done",
                                Anchor = Anchor.CentreLeft,
                                Origin = Anchor.CentreLeft,
                                Font = OffbeatFont.Mono(OffbeatFont.LABEL),
                                Colour = OffbeatColours.MUTED,
                            },
                        },
                    },
                    list,
                    new OffbeatButton("Hide this", Hide),
                },
            };
        }

        public IReadOnlyList<StartStep> Steps { get; }

        public int DoneCount
        {
            get
            {
                int done = 0;
                foreach (var step in Steps)
                    done += step.Done ? 1 : 0;
                return done;
            }
        }

        /// <summary>Whether Home should show it: something's left to do and the player hasn't hidden it.</summary>
        public static bool ShouldShow(IReadOnlyList<StartStep> steps, LocalDatabase? database)
        {
            ArgumentNullException.ThrowIfNull(steps);
            if (isHidden(database))
                return false;

            foreach (var step in steps)
            {
                if (!step.Done)
                    return true;
            }

            return false;
        }

        /// <summary>Raised once it's hidden, so Home can show what it was standing in for.</summary>
        public event Action? Hidden;

        /// <summary>Hides it, for good if there's a database to remember that in.</summary>
        public override void Hide()
        {
            try
            {
                database?.SetSetting(HIDDEN_SETTING, "1");
            }
            catch (Exception e) when (e is Microsoft.Data.Sqlite.SqliteException or InvalidOperationException)
            {
                Logger.Error(e, "Couldn't remember hiding the getting-started list.");
            }

            this.FadeOut(100);
            Hidden?.Invoke();
        }

        private static bool isHidden(LocalDatabase? database)
        {
            try
            {
                return database?.GetSetting(HIDDEN_SETTING) == "1";
            }
            catch (Exception e) when (e is Microsoft.Data.Sqlite.SqliteException or InvalidOperationException)
            {
                Logger.Error(e, "Couldn't read whether the getting-started list was hidden.");
                return false;
            }
        }

        private static Container row(int index, StartStep step, bool isNext, Action<string> navigate)
        {
            var text = new FillFlowContainer
            {
                RelativeSizeAxes = Axes.X,
                AutoSizeAxes = Axes.Y,
                Direction = FillDirection.Vertical,
                Spacing = new osuTK.Vector2(0, 4),
                Padding = new MarginPadding { Left = 40 },
                Children = new Drawable[]
                {
                    new SpriteText
                    {
                        Text = step.Title,
                        Font = OffbeatFont.Sans(OffbeatFont.BODY, FontWeight.Medium),
                        Colour = step.Done ? OffbeatColours.MUTED : OffbeatColours.PAPER,
                    },
                    new Paragraph { Width = Paragraph.MEASURE - 40, Text = step.Done ? "Done." : step.Why },
                },
            };

            if (!step.Done)
            {
                text.Add(new OffbeatButton(step.Action, () => navigate(step.Destination), primary: isNext)
                {
                    Margin = new MarginPadding { Top = 6 },
                });
            }

            return new Container
            {
                RelativeSizeAxes = Axes.X,
                AutoSizeAxes = Axes.Y,
                Children = new Drawable[]
                {
                    // The step's number, in the mono face like every other figure; muted once it's done.
                    new SpriteText
                    {
                        Text = (index + 1).ToString(CultureInfo.InvariantCulture),
                        Font = OffbeatFont.Mono(OffbeatFont.BODY, FontWeight.Medium),
                        Colour = step.Done ? OffbeatColours.MUTED : isNext ? OffbeatColours.SIGNAL : OffbeatColours.PAPER,
                    },
                    text,
                },
            };
        }
    }
}
