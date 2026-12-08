using System;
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

        private FillFlowContainer setup = null!;
        private Container playing = null!, summary = null!;
        private Choice<int> drill = null!;
        private Choice<double> od = null!;
        private Choice<bool> metronome = null!, hitSounds = null!;
        private SpriteText description = null!, keys = null!, message = null!;
        private DrillSpec spec = null!;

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
                        },
                    },
                    playing = new Container { RelativeSizeAxes = Axes.X, AutoSizeAxes = Axes.Y, Alpha = 0 },
                    summary = new Container { RelativeSizeAxes = Axes.X, AutoSizeAxes = Axes.Y, Alpha = 0 },
                },
            };

            drill.Changed += _ => describe();
            describe();
            keys.Text = $"Tap with {currentKeys().Describe()} or the mouse buttons.";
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

            summary.Child = new FillFlowContainer
            {
                RelativeSizeAxes = Axes.X,
                AutoSizeAxes = Axes.Y,
                Direction = FillDirection.Vertical,
                Spacing = new osuTK.Vector2(0, 32),
                Children = new Drawable[]
                {
                    new SpriteText
                    {
                        Text = run.Completed ? run.Spec.Describe() : run.Spec.Describe() + " (stopped)",
                        Font = OffbeatFont.Sans(OffbeatFont.LEAD),
                        Colour = OffbeatColours.MUTED,
                    },
                    stats(run),
                    new FillFlowContainer
                    {
                        AutoSizeAxes = Axes.Both,
                        Direction = FillDirection.Horizontal,
                        Spacing = new osuTK.Vector2(16, 0),
                        Children = new Drawable[]
                        {
                            new OffbeatButton("Again", () =>
                            {
                                describe(); // a new seed
                                tryStart();
                            }, primary: true),
                            new OffbeatButton("Choose another", showSetup),
                        },
                    },
                },
            };

            playing.FadeOut(TRANSITION_MS);
            summary.FadeIn(TRANSITION_MS);
            Scroll.ScrollToStart(false);
        }

        private static FillFlowContainer stats(DrillRun run)
        {
            var flow = new FillFlowContainer
            {
                AutoSizeAxes = Axes.Both,
                Direction = FillDirection.Horizontal,
                Spacing = new osuTK.Vector2(64, 0),
            };

            if (run.Spec is SpeedTestDrill)
            {
                var taps = run.Sets.Count > 0 ? run.Sets[0].Judge.Taps : Array.Empty<DrillTap>();
                double seconds = taps.Count > 1 ? taps[^1].TimeNanos / 1e9 : 0;
                flow.Add(stat("Taps", taps.Count.ToString(CultureInfo.InvariantCulture), highlighted: true));
                flow.Add(stat("Taps per second", seconds > 0 ? (taps.Count / seconds).ToString("0.0", CultureInfo.InvariantCulture) : "–"));
                flow.Add(stat("BPM (1/4)", seconds > 0 ? (taps.Count / seconds * 15).ToString("0", CultureInfo.InvariantCulture) : "–"));
                return flow;
            }

            if (run.Sets.Count == 0)
                return flow;

            var last = run.Sets[^1].Judge.Stats;

            if (run.Spec is BpmLadderDrill ladder)
                flow.Add(stat("Highest set", $"{ladder.SetBpm(run.Sets[^1].Set).ToString("0.#", CultureInfo.InvariantCulture)} BPM", highlighted: true));

            flow.Add(stat("Accuracy", (last.Accuracy * 100).ToString("0.00", CultureInfo.InvariantCulture) + "%", highlighted: run.Spec is not BpmLadderDrill));
            flow.Add(stat("Unstable rate", last.UnstableRate.ToString("0", CultureInfo.InvariantCulture)));
            flow.Add(stat("Mean error", last.MeanErrorMs.ToString("+0.0;−0.0;0.0", CultureInfo.InvariantCulture) + " ms"));
            flow.Add(stat("Max combo", last.MaxCombo.ToString(CultureInfo.InvariantCulture) + "×"));
            flow.Add(stat("300 / 100 / 50 / miss", $"{last.Great} / {last.Ok} / {last.Meh} / {last.Miss}"));
            return flow;
        }

        private static Stat stat(string label, string value, bool highlighted = false) =>
            new Stat(label) { Value = value, Highlighted = highlighted };

        private void showSetup()
        {
            summary.FadeOut(TRANSITION_MS);
            setup.FadeIn(TRANSITION_MS);
            Scroll.ScrollToStart(false);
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
