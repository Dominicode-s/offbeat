using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Offbeat.Core.Drills;
using Offbeat.Core.Scoring;
using Offbeat.Game.Audio;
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
    /// The drill library: choose a drill and its settings (or a preset), play it, see the results, and look back at recent
    /// runs.
    /// </summary>
    public partial class DrillsScreen : OffbeatScreen
    {
        /// <summary>After a drill, clicks stay blocked this long so a mouse-button tap can't press a button.</summary>
        private const double unlock_delay_ms = 1000;

        public override string Title => "Drills";

        [Resolved(CanBeNull = true)]
        private ProfileStore? store { get; set; }

        [Resolved(CanBeNull = true)]
        private OffbeatShell? shell { get; set; }

        [Resolved(CanBeNull = true)]
        private Presence.RichPresence? presence { get; set; }

        [Resolved(CanBeNull = true)]
        private LocalDatabase? database { get; set; }

        [Resolved(CanBeNull = true)]
        private PlanStore? plans { get; set; }

        /// <summary>Whether the last run's achievements have been worked out (for tests).</summary>
        public bool AchievementsChecked { get; private set; }

        /// <summary>Achievements the last run earned (for tests).</summary>
        public IReadOnlyList<Core.Progress.Earned> LastAchievements { get; private set; } = Array.Empty<Core.Progress.Earned>();

        [Resolved(CanBeNull = true)]
        private RunStore? runs { get; set; }

        [Resolved(CanBeNull = true)]
        private Online.Submissions? submissions { get; set; }

        private SpriteText footnote = null!;

        /// <summary>The line under the results (saved, sent…), for tests.</summary>
        public string Footnote => footnote?.Text.ToString() ?? string.Empty;

        [Resolved(CanBeNull = true)]
        private AudioOutputMonitor? outputMonitor { get; set; }

        /// <summary>The offset drills will be judged at (0 for none).</summary>
        public long OffsetNanos => offsetNanos;

        /// <summary>Whether drills are judged at the measured offset (for tests).</summary>
        internal bool UseOffset
        {
            get => useOffset.Current;
            set => useOffset.Current = value;
        }

        private const int recent_count = 5;
        private FillFlowContainer recent = null!;

        /// <summary>The last run saved this visit.</summary>
        public StoredRun? LastSaved { get; private set; }

        private FillFlowContainer setup = null!;
        private Container playing = null!, summary = null!;
        private DrillEditor editor = null!;
        private Choice<bool> useOffset = null!;
        private FillFlowContainer offsetRow = null!;
        private long offsetNanos;
        private readonly osu.Framework.Bindables.Bindable<AudioDeviceIdentity?> output = new osu.Framework.Bindables.Bindable<AudioDeviceIdentity?>();
        private Choice<double> od = null!;
        private Notice rankedNote = null!;

        /// <summary>The ranked drill being set up, if the player came from a leaderboard: played exactly (seed and OD).</summary>
        public Online.RankedDrillInfo? Ranked { get; private set; }

        private DrillSpec? rankedSpec;
        private Choice<bool> metronome = null!, hitSounds = null!, raceBest = null!;
        private Notice ghostNote = null!;
        private (Ghost Ghost, Online.RankedDrillInfo Drill)? boardGhost;
        private CancellationTokenSource? fetchingGhost;
        private Paragraph keys = null!;
        private Notice message = null!, offsetNote = null!;
        private Paragraph offsetInfo = null!;
        private SpriteText drillSummary = null!;
        private Maps.MapPicker mapPicker = null!;

        [Resolved(CanBeNull = true)]
        private Maps.MapImports? mapImports { get; set; }

        /// <summary>Choosing a map's section (for tests).</summary>
        public Maps.MapPicker MapPicker => mapPicker;

        /// <summary>The results of the last drill, while shown.</summary>
        public DrillResults? Results { get; private set; }

        /// <summary>The player of the drill in progress or just finished.</summary>
        public DrillPlayer? Player { get; private set; }

        [BackgroundDependencyLoader]
        private void load()
        {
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
                            new FillFlowContainer
                            {
                                RelativeSizeAxes = Axes.X,
                                AutoSizeAxes = Axes.Y,
                                Direction = FillDirection.Vertical,
                                Spacing = new osuTK.Vector2(0, 24),
                                Children = new Drawable[]
                                {
                                    editor = new DrillEditor
                                    {
                                        ShowDescription = false,
                                        SourcePicker = mapPicker = new Maps.MapPicker(Maps.MapLibrary.StableSongsFolder()),
                                    },
                                    Field.Group(
                                        Field.Row("Difficulty (OD)", od = new Choice<double>(new[] { (5.0, "5"), (6.0, "6"), (7.0, "7"), (8.0, "8"), (9.0, "9"), (10.0, "10") }, 8)),
                                        Field.Row("Metronome", metronome = new Choice<bool>(new[] { (true, "On"), (false, "Off") }, true)),
                                        Field.Row("Hit sounds", hitSounds = new Choice<bool>(new[] { (true, "On"), (false, "Off") }, true)),
                                        offsetRow = Field.Row("Your offset", useOffset = new Choice<bool>(new[] { (true, "Use it"), (false, "Off") }, true)),
                                        Field.Row("Race your best", raceBest = new Choice<bool>(new[] { (true, "On"), (false, "Off") }, false))),
                                },
                            },
                            new FillFlowContainer
                            {
                                AutoSizeAxes = Axes.Both,
                                Direction = FillDirection.Vertical,
                                Spacing = new osuTK.Vector2(0, 12),
                                Children = new Drawable[]
                                {
                                    rankedNote = new Notice(),
                                    ghostNote = new Notice(),
                                    offsetNote = new Notice(),
                                    offsetInfo = new Paragraph(),
                                },
                            },
                            new FillFlowContainer
                            {
                                AutoSizeAxes = Axes.Both,
                                Direction = FillDirection.Vertical,
                                Spacing = new osuTK.Vector2(0, 12),
                                Children = new Drawable[]
                                {
                                    new FillFlowContainer
                                    {
                                        AutoSizeAxes = Axes.Both,
                                        Direction = FillDirection.Horizontal,
                                        Spacing = new osuTK.Vector2(16, 0),
                                        Children = new Drawable[]
                                        {
                                            new OffbeatButton("Start", start, primary: true),
                                            drillSummary = new SpriteText
                                            {
                                                Anchor = Anchor.CentreLeft,
                                                Origin = Anchor.CentreLeft,
                                                Font = OffbeatFont.Sans(OffbeatFont.BODY, FontWeight.Medium),
                                                Colour = OffbeatColours.PAPER,
                                            },
                                        },
                                    },
                                    keys = new Paragraph(OffbeatFont.LABEL),
                                    message = new Notice(OffbeatColours.HIT_50),
                                },
                            },
                            recent = new FillFlowContainer
                            {
                                Width = Paragraph.MEASURE,
                                AutoSizeAxes = Axes.Y,
                                Direction = FillDirection.Vertical,
                                Margin = new MarginPadding { Top = 16 },
                            },
                        },
                    },
                    playing = new Container { RelativeSizeAxes = Axes.X, AutoSizeAxes = Axes.Y, Alpha = 0 },
                    summary = new Container { RelativeSizeAxes = Axes.X, AutoSizeAxes = Axes.Y, Alpha = 0 },
                },
            };

            showOffset();
            useOffset.Changed += _ => showOffset();

            showDrillSummary();
            mapPicker.Chosen += section => editor.Load(section);

            // Changing anything turns a ranked drill into a practice run.
            editor.Changed += spec =>
            {
                showDrillSummary();

                if (rankedSpec != null && spec != rankedSpec with { Seed = 0 })
                    clearRanked();
            };
            od.Changed += value =>
            {
                if (Ranked != null && value != Ranked.OverallDifficulty)
                    clearRanked();
            };
            if (outputMonitor != null)
            {
                output.BindTo(outputMonitor.Current);
                output.BindValueChanged(_ => showOffset());
            }
            keys.Text = $"Tap with {currentKeys().Describe()} or the mouse buttons.";
            showRecent();
        }

        protected override void LoadComplete()
        {
            base.LoadComplete();

            // Before anything's saved: what's already earned isn't news (only matters the very first time).
            new Progress.AchievementTracker(database, runs, store, plans).Prime();

            if (mapImports != null)
            {
                mapImports.Requested += openDropped;
                if (mapImports.Take() is string dropped)
                    openDropped(dropped);
            }

            if (submissions?.TakePlayRequest() is Online.RankedDrillInfo request)
            {
                var ghost = submissions.TakeGhostRequest();
                PlayRanked(request);
                if (ghost is var (runId, player) && Ranked == request)
                    RaceRun(request, runId, player);
            }
        }

        /// <summary>Sets up a ranked drill exactly as the leaderboard has it.</summary>
        public void PlayRanked(Online.RankedDrillInfo drill)
        {
            ArgumentNullException.ThrowIfNull(drill);

            if (drill.TryReadSpec() is not DrillSpec spec)
            {
                message.Text = "This version of Offbeat can't play that drill. Update it.";
                return;
            }

            // Checked before changing anything, so a drill that can't be played ranked leaves setup as it was.
            if (od.Options.All(o => o != drill.OverallDifficulty))
            {
                message.Text = $"That drill is ranked at OD {drill.OverallDifficulty.ToString(CultureInfo.InvariantCulture)}, which this version can't set.";
                return;
            }

            editor.Load(spec);
            od.Current = drill.OverallDifficulty;

            Ranked = drill;
            rankedSpec = spec;
            rankedNote.Text = $"Ranked: {drill.Title}, at OD {drill.OverallDifficulty.ToString(CultureInfo.InvariantCulture)}. "
                              + "Change anything and it becomes a practice run.";
        }

        /// <summary>Whether to race your best run of the drill.</summary>
        public bool RaceBest
        {
            get => raceBest.Current;
            set => raceBest.Current = value;
        }

        /// <summary>The ghost the next run will race, if any (for tests).</summary>
        public Ghost? NextGhost => ghostFor(rankedSpec ?? editor.Spec, od.Current);

        /// <summary>Fetches a leaderboard run of the ranked drill to race.</summary>
        public void RaceRun(Online.RankedDrillInfo drill, long runId, string player)
        {
            if (submissions == null)
                return;

            fetchingGhost?.Cancel();
            fetchingGhost = new CancellationTokenSource();
            var token = fetchingGhost.Token;
            ghostNote.Text = $"Fetching {player}'s run…";

            _ = Task.Run(async () =>
            {
                try
                {
                    var run = await submissions.FetchGhostAsync(drill, runId, token).ConfigureAwait(false);
                    Schedule(() =>
                    {
                        if (token.IsCancellationRequested)
                            return;
                        if (Ranked != drill)
                        {
                            ghostNote.Text = string.Empty;
                            return;
                        }
                        boardGhost = (new Ghost(run, player), drill);
                        ghostNote.Text = $"Racing {player}'s run from the leaderboard.";
                    });
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                }
                catch (Exception e) when (e is Online.OnlineException or FormatException or ArgumentException)
                {
                    Schedule(() =>
                    {
                        if (!token.IsCancellationRequested)
                            ghostNote.Text = e is ArgumentException ? $"{player}'s run can't be read by this version of Offbeat." : $"Couldn't get {player}'s run: {e.Message}";
                    });
                }
            }, CancellationToken.None);
        }

        /// <summary>
        /// What to race: a leaderboard run fetched for this ranked drill, else your best at this drill and OD if chosen.
        /// </summary>
        private Ghost? ghostFor(DrillSpec spec, double overallDifficulty)
        {
            if (boardGhost is var (ghost, drill) && Ranked == drill)
                return ghost;
            if (!raceBest.Current || runs == null)
                return null;

            try
            {
                return runs.PersonalBest(spec, overallDifficulty) is StoredRun best && runs.Load(best.Id) is DrillRun run ? new Ghost(run, "your best") : null;
            }
            catch (Exception e) when (e is FormatException or ArgumentException or Microsoft.Data.Sqlite.SqliteException or InvalidOperationException)
            {
                Logger.Error(e, "Couldn't load the best run to race.");
                return null;
            }
        }

        private void clearRanked()
        {
            fetchingGhost?.Cancel();
            boardGhost = null;
            ghostNote.Text = string.Empty;
            Ranked = null;
            rankedSpec = null;
            rankedNote.Text = string.Empty;
        }

        /// <summary>The library (for tests).</summary>
        public DrillEditor Editor => editor;

        /// <summary>Starts <paramref name="spec"/> (for tests).</summary>
        public string? StartDrill(DrillSpec spec)
        {
            editor.Load(spec);
            return tryStart();
        }

        /// <summary>
        /// The player's measured offset: their latest audio-mode offset test on this profile (its mean hit error). Taken off
        /// every tap and the notes are drawn that much later, so drills play as osu! would at that offset.
        /// </summary>
        private void showOffset()
        {
            OffsetResult? latest = null;

            try
            {
                if (store?.IsAvailable == true)
                    latest = store.LatestAudioResult(store.Current());
            }
            catch (Exception e) when (e is Microsoft.Data.Sqlite.SqliteException or InvalidOperationException or ArgumentException)
            {
                Logger.Error(e, "Couldn't read the offset.");
            }

            if (latest == null)
            {
                offsetRow.Hide();
                offsetNanos = 0;
                offsetInfo.Text = string.Empty;
                offsetNote.Text = "Run the offset test first, so drills are judged at your offset. Until then the notes reach the line when the "
                                  + "sound card plays each click, which on wireless headphones is before you hear it.";
                return;
            }

            // Only an offset the Offset screen would recommend, measured on the output playing now.
            if (!OffsetRecommendation.IsReliable(latest.MeanNanos, 60e9 / latest.Bpm))
            {
                offsetRow.Hide();
                offsetNanos = 0;
                offsetInfo.Text = string.Empty;
                offsetNote.Text = "Your last offset test didn't give a reliable offset, so drills are judged without one and the notes may run "
                                  + "ahead of what you hear. "
                                  + (latest.Bpm <= OffsetTestSession.AUDIO_MIN_BPM
                                      ? "Your audio's delay is more than osu!'s offset can make up for; wired headphones or speakers will help."
                                      : "Run it again; on wireless headphones, at 60 BPM.");
                return;
            }

            if (ProfileStore.NeedsRetest(latest, outputMonitor?.Current.Value))
            {
                offsetRow.Hide();
                offsetNanos = 0;
                offsetInfo.Text = string.Empty;
                offsetNote.Text = $"Your offset was measured on {latest.Device!.Name}, not the output playing now, so drills ignore it and the "
                                  + "notes may run ahead of what you hear. Run the offset test on this output.";
                return;
            }

            offsetRow.Show();
            offsetNanos = useOffset.Current ? (long)Math.Round(latest.MeanNanos) : 0;
            string ms = Math.Abs(latest.MeanNanos / 1e6).ToString("0.0", CultureInfo.InvariantCulture);
            string late = latest.MeanNanos >= 0 ? "late" : "early";
            offsetNote.Text = string.Empty;
            offsetInfo.Text = useOffset.Current
                ? $"Judged at your offset (you tap {ms} ms {late} by the sound card), as osu! would with it set."
                : $"Judged against the sound card's own timing, ignoring your offset (you tap {ms} ms {late}). "
                  + "The notes are drawn at that timing too, so on wireless headphones they'll reach the line before you hear the click.";
        }

        private void start() => tryStart();

        private string? tryStart()
        {
            message.Text = string.Empty;
            if (editor.Problem != null)
            {
                // Already shown beside Start, in place of the drill's summary.
                if (setup.Alpha < 1)
                    showSetup();
                return editor.Problem;
            }

            // A ranked drill keeps its seed (everyone plays the same notes); anything else gets a fresh one.
            var spec = rankedSpec ?? editor.Spec with { Seed = (ulong)Random.Shared.NextInt64() };
            var player = new DrillPlayer(spec, new DrillSettings(od.Current, metronome.Current, hitSounds.Current, currentKeys(), offsetNanos))
            {
                Ghost = ghostFor(spec, od.Current),
            };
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
            presence?.Training(spec.Describe(), Ranked != null ? "Ranked" : null);
            shell?.InputLocked = true;

            setup.FadeOut(TRANSITION_MS);
            summary.FadeOut(TRANSITION_MS);
            playing.FadeIn(TRANSITION_MS);
            Scroll.ScrollToStart(false);
            return null;
        }

        private void showSummary(DrillRun run)
        {
            presence?.Stopped();

            // This run's, or none: a failed save mustn't leave the last run's to be submitted again.
            LastSaved = null;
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

            var note = footnote;
            string online = string.Empty, achieved = string.Empty;
            void showNote()
            {
                if (note.Parent != null)
                    note.Text = string.Join(" ", new[] { saved, online, achieved }.Where(t => t.Length > 0));
            }

            // A ranked drill's run goes to the leaderboard too.
            if (LastSaved is StoredRun stored && submissions != null)
            {
                submissions.Submit(stored, message =>
                {
                    online = message;
                    showNote();
                });
            }

            // Achievements: worked out from the whole history, so off the update thread.
            LastAchievements = Array.Empty<Core.Progress.Earned>();
            AchievementsChecked = false;
            if (LastSaved != null)
            {
                var tracker = new Progress.AchievementTracker(database, runs, store, plans);
                Task.Run(tracker.TakeNew).ContinueWith(t => Schedule(() =>
                {
                    AchievementsChecked = true;
                    if (!t.IsCompletedSuccessfully)
                    {
                        Logger.Error(t.Exception, "Couldn't check achievements.");
                        return;
                    }

                    LastAchievements = t.Result;
                    if (t.Result.Count > 0)
                    {
                        achieved = "Achievement" + (t.Result.Count > 1 ? "s" : string.Empty) + ": " + string.Join(", ", t.Result.Select(a => a.Achievement.Title)) + ".";
                        showNote();
                    }
                }), TaskScheduler.Default);
            }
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
                    new FillFlowContainer
                    {
                        AutoSizeAxes = Axes.Both,
                        Direction = FillDirection.Horizontal,
                        Spacing = new osuTK.Vector2(8, 0),
                        Children = new Drawable[]
                        {
                            new OffbeatButton(fromHistory ? "Play this drill" : "Again", () =>
                            {
                                editor.Load(run.Spec);
                                tryStart();
                            }, primary: true),
                            new OffbeatButton(fromHistory ? "Back" : "Choose another", showSetup),
                            // Saved, sent to the leaderboard…: beside the buttons, where the eye already is.
                            this.footnote = new SpriteText
                            {
                                Text = footnote,
                                Anchor = Anchor.CentreLeft,
                                Origin = Anchor.CentreLeft,
                                Margin = new MarginPadding { Left = 8 },
                                Font = OffbeatFont.Sans(OffbeatFont.BODY),
                                Colour = OffbeatColours.MUTED,
                            },
                        },
                    },
                },
            };

            playing.FadeOut(TRANSITION_MS);
            summary.FadeIn(TRANSITION_MS);
            Scroll.ScrollToStart(false);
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

            recent.Add(new SpriteText { Text = "Recent", Font = OffbeatFont.Sans(OffbeatFont.LABEL), Colour = OffbeatColours.MUTED, Margin = new MarginPadding { Bottom = 4 } });
            foreach (var run in list)
            {
                string when = run.CreatedAt.ToLocalTime().ToString("d MMM HH:mm", CultureInfo.InvariantCulture);
                string result = run.Summary.Completed ? DrillResults.HeadlineFor(run.Spec, run.Summary) : "stopped";
                var stored = run;
                recent.Add(new ListRow($"{when} · {run.Spec.Describe()} · {result}", () => ShowStored(stored)));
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

        /// <summary>What Start will play, beside it; or why it can't, in place of that.</summary>
        private void showDrillSummary()
        {

            drillSummary.Text = editor.Problem ?? editor.Spec.Describe();
            drillSummary.Colour = editor.Problem == null ? OffbeatColours.PAPER : OffbeatColours.HIT_50;
        }

        /// <summary>A beatmap dropped on the window: set up a Map drill and open it.</summary>
        private void openDropped(string path)
        {
            mapImports?.Take();
            if (Player is { Run: null })
                return; // not in the middle of a drill

            if (setup.Alpha < 1)
                showSetup();
            if (editor.Spec is not MapSectionDrill)
                editor.Load(new MapSectionDrill());
            _ = mapPicker.Open(path);
        }

        public override bool OnExiting(ScreenExitEvent e)
        {
            mapImports?.Requested -= openDropped;
            fetchingGhost?.Cancel();

            // Stop straight away: taps mustn't keep scoring on a screen that's leaving.
            if (Player is { Run: null })
                Player.Stop();

            shell?.InputLocked = false;
            return base.OnExiting(e);
        }
    }
}
