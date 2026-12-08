using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Offbeat.Core.Drills;
using Offbeat.Core.Training;
using Offbeat.Game.Drills;
using Offbeat.Game.Graphics;
using Offbeat.Game.Shell;
using Offbeat.Game.Store;
using osu.Framework.Allocation;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Graphics.Sprites;
using osu.Framework.Logging;

namespace Offbeat.Game.Training
{
    /// <summary>
    /// Plays a training session: each drill for its sets, in order, showing after each run how it went against its target.
    /// An item's target counts as met if any of its sets meets it. Every run is kept in history like any other.
    /// </summary>
    public partial class SessionRunner : CompositeDrawable
    {
        private const double unlock_delay_ms = 1000;
        private static readonly CultureInfo invariant = CultureInfo.InvariantCulture;

        private readonly PlanSession session;
        private readonly DrillSettings settings;

        [Resolved(CanBeNull = true)]
        private RunStore? runs { get; set; }

        [Resolved(CanBeNull = true)]
        private ProfileStore? profiles { get; set; }

        [Resolved(CanBeNull = true)]
        private OffbeatShell? shell { get; set; }

        private SpriteText progress = null!, result = null!, message = null!;
        private Container stage = null!;
        private FillFlowContainer between = null!;
        private OffbeatButton next = null!, again = null!;
        private int item, set;
        private readonly bool[] met;
        private readonly bool[] finished;

        /// <summary>
        /// Raised once, when the session ends: (targets met, targets) and whether it counts: played to the end, with a
        /// finished (not stopped) run of every drill.
        /// </summary>
        public event Action<int, int, bool>? Finished;

        /// <summary>The drill being played (for tests).</summary>
        public DrillPlayer? Player { get; private set; }

        /// <summary>Whether the player chose to stop the session (rather than reaching its end).</summary>
        public bool StoppedByPlayer { get; private set; }

        public SessionRunner(PlanSession session, DrillSettings settings)
        {
            this.session = session ?? throw new ArgumentNullException(nameof(session));
            this.settings = settings ?? throw new ArgumentNullException(nameof(settings));
            met = new bool[session.Items.Count];
            finished = new bool[session.Items.Count];
        }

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
                    progress = new SpriteText { Font = OffbeatFont.Sans(OffbeatFont.LEAD), Colour = OffbeatColours.PAPER },
                    stage = new Container { RelativeSizeAxes = Axes.X, AutoSizeAxes = Axes.Y },
                    between = new FillFlowContainer
                    {
                        AutoSizeAxes = Axes.Both,
                        Direction = FillDirection.Vertical,
                        Spacing = new osuTK.Vector2(0, 12),
                        Alpha = 0,
                        Children = new Drawable[]
                        {
                            result = new SpriteText { Font = OffbeatFont.Sans(OffbeatFont.LEAD), Colour = OffbeatColours.PAPER },
                            new FillFlowContainer
                            {
                                AutoSizeAxes = Axes.Both,
                                Direction = FillDirection.Horizontal,
                                Spacing = new osuTK.Vector2(16, 0),
                                Margin = new MarginPadding { Left = -16 },
                                Children = new Drawable[]
                                {
                                    next = new OffbeatButton("Next", advance, primary: true),
                                    again = new OffbeatButton("Again", () => play()),
                                    new OffbeatButton("Stop the session", () =>
                                    {
                                        StoppedByPlayer = true;
                                        end(complete: false);
                                    }),
                                },
                            },
                        },
                    },
                    message = new SpriteText { Font = OffbeatFont.Sans(OffbeatFont.BODY), Colour = OffbeatColours.HIT_50 },
                },
            };
        }

        protected override void LoadComplete()
        {
            base.LoadComplete();
            play();
        }

        private PlanItem current => session.Items[item];

        private void play()
        {
            message.Text = string.Empty;
            between.Hide();

            // A fresh seed each time: the same settings, new notes.
            var spec = current.Drill with { Seed = (ulong)Random.Shared.NextInt64() };
            var player = new DrillPlayer(spec, settings);
            stage.Child = player;
            progress.Text = $"Drill {item + 1} of {session.Items.Count}, set {set + 1} of {current.Sets}: {current.Drill.Describe()}"
                            + (current.Target is PlanTarget t ? $" · target {t.Describe()}" : string.Empty);

            string? problem = player.Start();
            if (problem != null)
            {
                stage.Clear();
                message.Text = problem;
                showBetween(null);
                return;
            }

            Player = player;
            shell?.InputLocked = true;
            player.Finished += finishedRun;
        }

        private void finishedRun(DrillRun run)
        {
            Scheduler.AddDelayed(() => shell?.InputLocked = false, unlock_delay_ms);

            var summary = DrillSummary.Of(run);
            save(run);

            bool hit = current.Target?.IsMetBy(summary) ?? summary.Completed;
            if (current.Target != null && hit)
                met[item] = true;
            if (summary.Completed)
                finished[item] = true;

            stage.Clear();
            showBetween(summary, hit);
        }

        private void showBetween(DrillSummary? summary, bool hit = false)
        {
            if (summary != null)
            {
                string numbers = current.Drill is SpeedTestDrill
                    ? $"{summary.TapsPerSecond.ToString("0.00", invariant)} taps/s"
                    : $"Accuracy {(summary.Accuracy * 100).ToString("0.00", invariant)}%, UR {summary.UnstableRate.ToString("0", invariant)}";
                result.Text = current.Target == null ? numbers : $"{numbers}: target {(hit ? "met" : "not met")}.";
            }
            else
            {
                result.Text = string.Empty;
            }

            bool last = item == session.Items.Count - 1 && set == current.Sets - 1;
            next.Text = last ? "Finish the session" : "Next";
            again.Alpha = summary == null ? 0 : 1;
            between.Show();
        }

        private void advance()
        {
            if (++set >= current.Sets)
            {
                set = 0;
                if (++item >= session.Items.Count)
                {
                    end(complete: true);
                    return;
                }
            }

            play();
        }

        private void end(bool complete)
        {
            Player?.Stop();
            between.Hide();
            stage.Clear();
            shell?.InputLocked = false;

            int targets = session.Items.Count(i => i.Target != null);
            Finished?.Invoke(met.Count(m => m), targets, complete && finished.All(f => f));
        }

        private void save(DrillRun run)
        {
            try
            {
                if (runs?.IsAvailable == true)
                    runs.Save(run, profiles?.IsAvailable == true ? profiles.Current() : null);
            }
            catch (Exception e) when (e is Microsoft.Data.Sqlite.SqliteException or InvalidOperationException or ArgumentException)
            {
                Logger.Error(e, "Couldn't save a training run.");
            }
        }
    }
}
