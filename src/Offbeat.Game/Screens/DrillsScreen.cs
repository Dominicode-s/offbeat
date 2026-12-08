using System;
using System.Collections.Generic;
using System.Globalization;
using Offbeat.Core.Drills;
using Offbeat.Game.Drills;
using Offbeat.Game.Graphics;
using Offbeat.Game.Shell;
using Offbeat.Game.Store;
using osu.Framework.Allocation;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Graphics.Sprites;
using osu.Framework.Logging;
using osu.Framework.Screens;

namespace Offbeat.Game.Screens
{
    /// <summary>
    /// Pick a drill and play it. A short list of ready-made drills for now; the full library with configuration and
    /// presets comes later.
    /// </summary>
    public partial class DrillsScreen : OffbeatScreen
    {
        /// <summary>After a drill, clicks stay blocked this long so a mouse-button tap can't press a button.</summary>
        private const double unlock_delay_ms = 1000;

        private static readonly (string Name, Func<ulong, DrillSpec> Make)[] drills =
        {
            ("Stream", seed => new StreamDrill { Seed = seed, Bpm = 180, Notes = 128 }),
            ("Burst", seed => new BurstDrill { Seed = seed, Bpm = 200, BurstSize = 5, GapQuarters = 3, Bursts = 32 }),
            ("Deathstream", seed => new DeathstreamDrill { Seed = seed, StartBpm = 170, EndBpm = 190, Seconds = 60 }),
            ("Speed", seed => new SpeedTestDrill { Seed = seed, Seconds = 10 }),
            ("Single-tap", seed => new SingleTapDrill { Seed = seed, Bpm = 160, Snap = SingleTapSnap.Half, Notes = 128 }),
            ("Alternate", seed => new AlternateCheckDrill { Seed = seed, Bpm = 160, Notes = 128 }),
            ("Rhythm", seed => new RhythmDrill { Seed = seed, Bpm = 150, Beats = 64 }),
            ("Gallop", seed => new GallopDrill { Seed = seed, Bpm = 180, Pattern = GallopPattern.Gallop, Beats = 64 }),
            ("Ladder", seed => new BpmLadderDrill { Seed = seed, StartBpm = 150, StepBpm = 10, NotesPerSet = 64, MaxSets = 10 }),
        };

        public override string Title => "Drills";

        [Resolved(CanBeNull = true)]
        private ProfileStore? store { get; set; }

        [Resolved(CanBeNull = true)]
        private OffbeatShell? shell { get; set; }

        [Resolved(CanBeNull = true)]
        private RunStore? runs { get; set; }

        private const int recent_count = 5;
        private FillFlowContainer recent = null!;

        /// <summary>The last run saved this visit.</summary>
        public StoredRun? LastSaved { get; private set; }

        private FillFlowContainer setup = null!;
        private Container playing = null!, summary = null!;
        private Choice<int> drill = null!;
        private Choice<double> od = null!;
        private Choice<bool> metronome = null!, hitSounds = null!;
        private SpriteText description = null!, keys = null!, message = null!;
        private DrillSpec spec = null!;

        /// <summary>The results of the last drill, while shown.</summary>
        public DrillResults? Results { get; private set; }

        /// <summary>The player of the drill in progress or just finished.</summary>
        public DrillPlayer? Player { get; private set; }

        [BackgroundDependencyLoader]
        private void load()
        {
            var choices = new (int, string)[drills.Length];
            for (int i = 0; i < drills.Length; i++)
                choices[i] = (i, drills[i].Name);

            Body.Child = new Container
            {
                RelativeSizeAxes = Axes.X,
                AutoSizeAxes = Axes.Y,
                Children = new Drawable[]
                {
                    setup = new FillFlowContainer
                    {
                        RelativeSizeAxes = Axes.X,
                        AutoSizeAxes = Axes.Y,
                        Direction = FillDirection.Vertical,
                        Spacing = new osuTK.Vector2(0, 32),
                        Children = new Drawable[]
                        {
                            labelled("Drill", new FillFlowContainer
                            {
                                AutoSizeAxes = Axes.Both,
                                Direction = FillDirection.Vertical,
                                Spacing = new osuTK.Vector2(0, 8),
                                Children = new Drawable[]
                                {
                                    drill = new Choice<int>(choices, 0),
                                    description = new SpriteText { Font = OffbeatFont.Sans(OffbeatFont.BODY), Colour = OffbeatColours.MUTED },
                                },
                            }),
                            labelled("Overall difficulty (OD)", od = new Choice<double>(new[] { (5.0, "5"), (6.0, "6"), (7.0, "7"), (8.0, "8"), (9.0, "9"), (10.0, "10") }, 8)),
                            new FillFlowContainer
                            {
                                AutoSizeAxes = Axes.Both,
                                Direction = FillDirection.Horizontal,
                                Spacing = new osuTK.Vector2(48, 0),
                                Children = new Drawable[]
                                {
                                    labelled("Metronome", metronome = new Choice<bool>(new[] { (true, "On"), (false, "Off") }, true)),
                                    labelled("Hit sounds", hitSounds = new Choice<bool>(new[] { (true, "On"), (false, "Off") }, true)),
                                },
                            },
                            keys = new SpriteText { Font = OffbeatFont.Sans(OffbeatFont.BODY), Colour = OffbeatColours.MUTED },
                            new OffbeatButton("Start", start, primary: true),
                            message = new SpriteText { Font = OffbeatFont.Sans(OffbeatFont.BODY), Colour = OffbeatColours.PAPER },
                            recent = new FillFlowContainer
                            {
                                AutoSizeAxes = Axes.Both,
                                Direction = FillDirection.Vertical,
                                Spacing = new osuTK.Vector2(0, 0),
                            },
                        },
                    },
                    playing = new Container { RelativeSizeAxes = Axes.X, AutoSizeAxes = Axes.Y, Alpha = 0 },
                    summary = new Container { RelativeSizeAxes = Axes.X, AutoSizeAxes = Axes.Y, Alpha = 0 },
                },
            };

            drill.Changed += _ => describe();
            describe();
            keys.Text = $"Tap with {currentKeys().Describe()} or the mouse buttons.";
            showRecent();
        }

        /// <summary>Starts drill <paramref name="index"/> of the list (for tests).</summary>
        public string? StartDrill(int index)
        {
            drill.Current = index;
            describe();
            return tryStart();
        }

        private void describe()
        {
            spec = drills[drill.Current].Make((ulong)Random.Shared.NextInt64());
            description.Text = spec.Describe();
        }

        private void start() => tryStart();

        private string? tryStart()
        {
            message.Text = string.Empty;
            var player = new DrillPlayer(spec, new DrillSettings(od.Current, metronome.Current, hitSounds.Current, currentKeys()));
            playing.Child = player;

            string? problem = player.Start();
            if (problem != null)
            {
                playing.Clear();

                // From the results, the message is on the setup panel: go back to it so it's seen.
                if (setup.Alpha < 1)
                    showSetup();
                message.Text = problem;
                return problem;
            }

            Player = player;
            player.Finished += showSummary;
            shell?.InputLocked = true;

            setup.FadeOut(TRANSITION_MS);
            summary.FadeOut(TRANSITION_MS);
            playing.FadeIn(TRANSITION_MS);
            Scroll.ScrollToStart(false);
            return null;
        }

        private void showSummary(DrillRun run)
        {
            Scheduler.AddDelayed(() =>
            {
                if (Player?.Run == run)
                    shell?.InputLocked = false;
            }, unlock_delay_ms);

            // The best before this run, then this run saved: so it's compared with what it had to beat.
            StoredRun? best = null;
            string saved;

            if (runs?.IsAvailable != true)
            {
                saved = "Not saved: progress isn't being saved this session.";
            }
            else
            {
                try
                {
                    best = runs.PersonalBest(run.Spec, run.OverallDifficulty);
                    LastSaved = runs.Save(run, currentProfile());
                    saved = runs.IsTemporary ? "Kept for this session only." : "Saved.";
                }
                catch (Exception e) when (e is Microsoft.Data.Sqlite.SqliteException or InvalidOperationException)
                {
                    Logger.Error(e, "Couldn't save the drill run.");
                    saved = "Couldn't save this run.";
                }
            }

            showResults(run, Player!.Settings.Keys, best?.Summary, saved, fromHistory: false);
        }

        /// <summary>Shows a stored run again, re-scored from its log (for tests and the recent list).</summary>
        public void ShowStored(StoredRun stored)
        {
            ArgumentNullException.ThrowIfNull(stored);

            DrillRun? run;
            StoredRun? best;

            try
            {
                run = runs?.Load(stored.Id);
                best = runs?.PersonalBest(stored.Spec, stored.OverallDifficulty, before: stored.Id);
            }
            catch (Exception e) when (e is Microsoft.Data.Sqlite.SqliteException or InvalidOperationException or FormatException)
            {
                Logger.Error(e, "Couldn't load a stored drill run.");
                message.Text = "Couldn't open that run.";
                return;
            }

            if (run == null)
                return;

            showResults(run, currentKeys(), best?.Summary, $"Played {stored.CreatedAt.ToLocalTime().ToString("d MMM yyyy, HH:mm", CultureInfo.InvariantCulture)}.", fromHistory: true);
            setup.FadeOut(TRANSITION_MS);
        }

        private void showResults(DrillRun run, DrillKeys keys, DrillSummary? best, string footnote, bool fromHistory)
        {
            summary.Child = new FillFlowContainer
            {
                RelativeSizeAxes = Axes.X,
                AutoSizeAxes = Axes.Y,
                Direction = FillDirection.Vertical,
                Spacing = new osuTK.Vector2(0, 32),
                Children = new Drawable[]
                {
                    Results = new DrillResults(run, keys, best),
                    new SpriteText { Text = footnote, Font = OffbeatFont.Sans(OffbeatFont.LABEL), Colour = OffbeatColours.MUTED },
                    new FillFlowContainer
                    {
                        AutoSizeAxes = Axes.Both,
                        Direction = FillDirection.Horizontal,
                        Spacing = new osuTK.Vector2(16, 0),
                        Children = new Drawable[]
                        {
                            new OffbeatButton(fromHistory ? "Play this drill" : "Again", () =>
                            {
                                selectDrillOf(run.Spec);
                                spec = run.Spec with { Seed = (ulong)Random.Shared.NextInt64() };
                                description.Text = spec.Describe();
                                tryStart();
                            }, primary: true),
                            new OffbeatButton(fromHistory ? "Back" : "Choose another", showSetup),
                        },
                    },
                },
            };

            playing.FadeOut(TRANSITION_MS);
            summary.FadeIn(TRANSITION_MS);
            Scroll.ScrollToStart(false);
        }

        /// <summary>Points the drill picker at <paramref name="played"/>'s type, so setup shows what will play.</summary>
        private void selectDrillOf(DrillSpec played)
        {
            for (int i = 0; i < drills.Length; i++)
            {
                if (drills[i].Make(0).GetType() == played.GetType())
                    drill.Current = i;
            }
        }

        private void showSetup()
        {
            summary.FadeOut(TRANSITION_MS);
            setup.FadeIn(TRANSITION_MS);
            Scroll.ScrollToStart(false);
            showRecent();
        }

        /// <summary>The last few runs on the setup panel, each opening its results.</summary>
        private void showRecent()
        {
            IReadOnlyList<StoredRun> list;

            try
            {
                list = runs?.Recent(recent_count) ?? Array.Empty<StoredRun>();
            }
            catch (Exception e) when (e is Microsoft.Data.Sqlite.SqliteException or InvalidOperationException)
            {
                Logger.Error(e, "Couldn't read recent drill runs.");
                list = Array.Empty<StoredRun>();
            }

            recent.Clear();
            recent.Alpha = list.Count > 0 ? 1 : 0;
            if (list.Count == 0)
                return;

            recent.Add(new SpriteText { Text = "Recent", Font = OffbeatFont.Sans(OffbeatFont.LABEL), Colour = OffbeatColours.MUTED });
            foreach (var run in list)
            {
                string when = run.CreatedAt.ToLocalTime().ToString("d MMM HH:mm", CultureInfo.InvariantCulture);
                string result = run.Summary.Completed ? DrillResults.HeadlineFor(run.Spec, run.Summary) : "stopped";
                var stored = run;
                recent.Add(new OffbeatButton($"{when} · {run.Spec.Describe()} · {result}", () => ShowStored(stored)) { X = -16 });
            }
        }

        private HardwareProfile? currentProfile()
        {
            try
            {
                return store?.IsAvailable == true ? store.Current() : null;
            }
            catch (Exception e) when (e is Microsoft.Data.Sqlite.SqliteException or InvalidOperationException or ArgumentException)
            {
                Logger.Error(e, "Couldn't read the current profile.");
                return null;
            }
        }

        private DrillKeys currentKeys()
        {
            if (store?.IsAvailable != true)
                return DrillKeys.DEFAULT;

            try
            {
                return DrillKeys.From(store.PreferredKeys(store.Current()));
            }
            catch (Exception e) when (e is Microsoft.Data.Sqlite.SqliteException or InvalidOperationException or ArgumentException)
            {
                Logger.Error(e, "Couldn't read the profile's keys.");
                return DrillKeys.DEFAULT;
            }
        }

        private static FillFlowContainer labelled(string label, Drawable content) => new FillFlowContainer
        {
            AutoSizeAxes = Axes.Both,
            Direction = FillDirection.Vertical,
            Spacing = new osuTK.Vector2(0, 8),
            Children = new[]
            {
                new SpriteText { Text = label, Font = OffbeatFont.Sans(OffbeatFont.LABEL), Colour = OffbeatColours.MUTED },
                content,
            },
        };

        public override bool OnExiting(ScreenExitEvent e)
        {
            // Stop straight away: taps mustn't keep scoring on a screen that's leaving.
            if (Player is { Run: null })
                Player.Stop();

            shell?.InputLocked = false;
            return base.OnExiting(e);
        }
    }
}
