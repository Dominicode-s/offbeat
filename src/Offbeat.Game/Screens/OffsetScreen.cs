using System;
using System.Globalization;
using Offbeat.Core.Input;
using Offbeat.Core.Scoring;
using Offbeat.Game.Audio;
using Offbeat.Game.Graphics;
using Offbeat.Game.Input;
using Offbeat.Game.Offset;
using Offbeat.Game.Shell;
using Offbeat.Game.Store;
using osu.Framework.Allocation;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Graphics.Shapes;
using osu.Framework.Graphics.Sprites;
using osu.Framework.Logging;
using osu.Framework.Screens;
using TimingClock = Offbeat.Core.Timing.Clock;

namespace Offbeat.Game.Screens
{
    /// <summary>
    /// The offset test: tap along to a steady beat until the scoring rules have enough data. Audio mode (clicks only) gives
    /// the value to use in osu!; visual and combined modes are diagnostics.
    /// </summary>
    /// <remarks>
    /// Nothing about the player's timing is shown while the test runs (no hit error, no early/late), so it can't bias
    /// them: only a neutral progress bar. Any key or mouse button counts as a tap; Escape stops.
    /// </remarks>
    public partial class OffsetScreen : OffbeatScreen
    {
        private const ushort vk_escape = 0x1B;
        private const double tempo_step = 10;
        private static readonly TimeSpan lead_in = TimeSpan.FromSeconds(1.5);
        private static readonly CultureInfo invariant = CultureInfo.InvariantCulture;

        public override string Title => "Offset";

        [Resolved]
        private TimedInputPump timedInput { get; set; } = null!;

        [Resolved]
        private MetronomeHost metronomeHost { get; set; } = null!;

        [Resolved(CanBeNull = true)]
        private OffbeatShell? shell { get; set; }

        [Resolved(CanBeNull = true)]
        private ProfileStore? store { get; set; }

        [Resolved(CanBeNull = true)]
        private AudioOutputMonitor? outputMonitor { get; set; }

        /// <summary>After a test, clicks stay blocked this long: a mouse-button tap a beat later mustn't press Start.</summary>
        private const double unlock_delay_ms = 1000;

        private FillFlowContainer setup = null!;
        private Container running = null!;
        private Container results = null!;
        private Choice<OffsetTestMode> mode = null!;
        private SpriteText modeDescription = null!, tempo = null!, status = null!, setupMessage = null!;
        private Box progressFill = null!;
        private ApproachCue cue = null!;
        private RetestReminder reminder = null!;
        private ProfilePicker? picker;

        private double bpm = OffsetTestSession.DEFAULT_BPM;
        private Metronome? metronome;
        private OffsetTestSession? session;
        private long beat0Time;

        /// <summary>The session in progress, if any.</summary>
        public OffsetTestSession? Session => session;

        /// <summary>The last completed session (for the results screen).</summary>
        public OffsetTestSession? Completed { get; private set; }

        /// <summary>The results view of the last completed test, while shown.</summary>
        public OffsetResults? Results { get; private set; }

        /// <summary>The result saved for the last completed test, if it was saved.</summary>
        public OffsetResult? LastSaved { get; private set; }

        /// <summary>The profile picker, if profiles are stored.</summary>
        public ProfilePicker? Picker => picker;

        /// <summary>The audio-output re-test reminder.</summary>
        public RetestReminder Reminder => reminder;

        /// <summary>Raised when a test completes.</summary>
        public event Action<OffsetTestSession>? TestCompleted;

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
                            new SpriteText
                            {
                                Text = "Tap along to a steady beat to find the offset to set in osu!.",
                                Font = OffbeatFont.Sans(OffbeatFont.LEAD),
                                Colour = OffbeatColours.MUTED,
                            },
                            reminder = new RetestReminder(),
                            store != null ? labelled("Profile", picker = new ProfilePicker()) : Empty(),
                            labelled("Mode", new FillFlowContainer
                            {
                                AutoSizeAxes = Axes.Both,
                                Direction = FillDirection.Vertical,
                                Spacing = new osuTK.Vector2(0, 8),
                                Children = new Drawable[]
                                {
                                    mode = new Choice<OffsetTestMode>(new[]
                                    {
                                        (OffsetTestMode.Audio, "Audio"),
                                        (OffsetTestMode.Visual, "Visual"),
                                        (OffsetTestMode.Combined, "Combined"),
                                    }, OffsetTestMode.Audio),
                                    modeDescription = new SpriteText { Font = OffbeatFont.Sans(OffbeatFont.BODY), Colour = OffbeatColours.MUTED },
                                },
                            }),
                            labelled("Tempo", new FillFlowContainer
                            {
                                AutoSizeAxes = Axes.Both,
                                Direction = FillDirection.Horizontal,
                                Spacing = new osuTK.Vector2(16, 0),
                                Children = new Drawable[]
                                {
                                    new OffbeatButton("−", () => changeTempo(-tempo_step)),
                                    tempo = new SpriteText
                                    {
                                        Anchor = Anchor.CentreLeft,
                                        Origin = Anchor.CentreLeft,
                                        Font = OffbeatFont.Mono(OffbeatFont.LEAD),
                                        Colour = OffbeatColours.PAPER,
                                    },
                                    new OffbeatButton("+", () => changeTempo(tempo_step)),
                                },
                            }),
                            new OffbeatButton("Start", start, primary: true),
                            setupMessage = new SpriteText { Font = OffbeatFont.Sans(OffbeatFont.BODY), Colour = OffbeatColours.PAPER },
                        },
                    },
                    results = new Container
                    {
                        RelativeSizeAxes = Axes.X,
                        AutoSizeAxes = Axes.Y,
                        Alpha = 0,
                    },
                    running = new Container
                    {
                        RelativeSizeAxes = Axes.X,
                        Height = 520,
                        Alpha = 0,
                        Children = new Drawable[]
                        {
                            cue = new ApproachCue { Y = -40 },
                            new FillFlowContainer
                            {
                                Anchor = Anchor.BottomCentre,
                                Origin = Anchor.BottomCentre,
                                AutoSizeAxes = Axes.Both,
                                Direction = FillDirection.Vertical,
                                Spacing = new osuTK.Vector2(0, 12),
                                Children = new Drawable[]
                                {
                                    status = new SpriteText
                                    {
                                        Anchor = Anchor.TopCentre,
                                        Origin = Anchor.TopCentre,
                                        Font = OffbeatFont.Sans(OffbeatFont.LEAD),
                                        Colour = OffbeatColours.PAPER,
                                    },
                                    new Container
                                    {
                                        Anchor = Anchor.TopCentre,
                                        Origin = Anchor.TopCentre,
                                        Width = 480,
                                        Height = 2,
                                        Children = new Drawable[]
                                        {
                                            new Box { RelativeSizeAxes = Axes.Both, Colour = OffbeatColours.RULE },
                                            progressFill = new Box { RelativeSizeAxes = Axes.Both, Width = 0, Colour = OffbeatColours.PAPER },
                                        },
                                    },
                                    new SpriteText
                                    {
                                        Anchor = Anchor.TopCentre,
                                        Origin = Anchor.TopCentre,
                                        Text = "Any key or mouse button taps. Escape stops.",
                                        Font = OffbeatFont.Sans(OffbeatFont.LABEL),
                                        Colour = OffbeatColours.MUTED,
                                    },
                                },
                            },
                        },
                    },
                },
            };

            mode.Changed += m =>
            {
                modeDescription.Text = describe(m);
                changeTempo(0); // Audio mode has its own tempo range
            };
            modeDescription.Text = describe(mode.Current);
            showTempo();

            picker?.Changed += _ => reminder.Refresh();
        }

        protected override void LoadComplete()
        {
            base.LoadComplete();
            timedInput.EventReceived += onInput;
            metronomeHost.MetronomeChanged += onMetronomeChanged;
        }

        /// <summary>Starts a test with the current settings. Public for tests.</summary>
        /// <exception cref="ArgumentOutOfRangeException">The tempo isn't allowed in that mode.</exception>
        public void StartTest(OffsetTestMode testMode, double testBpm)
        {
            if (!(testBpm >= OffsetTestSession.MinBpmFor(testMode) && testBpm <= OffsetTestSession.MaxBpmFor(testMode)))
                throw new ArgumentOutOfRangeException(nameof(testBpm), testBpm, $"Not an allowed tempo in {testMode} mode.");

            mode.Current = testMode;
            bpm = testBpm;
            showTempo();
            start();
        }

        private void start()
        {
            setupMessage.Text = string.Empty;
            metronome = metronomeHost.Metronome;

            if (!timedInput.IsPrecise)
            {
                setupMessage.Text = "Precise input isn't available, so the test can't measure your taps. Restart Offbeat and try again.";
                return;
            }

            if (metronome?.IsReady != true)
            {
                setupMessage.Text = "The audio clock isn't ready yet. Try again in a moment.";
                return;
            }

            session = new OffsetTestSession(mode.Current, bpm);
            metronome.Volume = session.Mode == OffsetTestMode.Visual ? 0 : 1;
            metronome.Start(bpm, lead_in, accentEvery: 4);
            metronome.TryGetBeatTime(0, out beat0Time);
            cue.SetBeatInterval(60_000 / bpm);
            lockInput();

            cue.Alpha = session.Mode == OffsetTestMode.Audio ? 0 : 1;
            status.Text = "Get ready";
            progressFill.Width = 0;
            setup.FadeOut(TRANSITION_MS);
            results.FadeOut(TRANSITION_MS);
            running.FadeIn(TRANSITION_MS);
            Scroll.ScrollToStart(false);
        }

        private void stop(string? message)
        {
            metronome?.Stop();
            session = null;
            unlockInputSoon();
            setupMessage.Text = message ?? string.Empty;
            running.FadeOut(TRANSITION_MS);
            setup.FadeIn(TRANSITION_MS);
        }

        private void onInput(TimedInputEvent e)
        {
            if (session == null || metronome == null || !e.IsPress)
                return;

            if (e.Kind == InputKind.KeyDown && e.Code == vk_escape)
            {
                stop("Stopped.");
                return;
            }

            if (metronome.TryGetNearestBeat(e.Time, out long beat, out long beatTime))
                session.Add(e.Time, beat, beatTime);

            if (session.IsComplete)
                complete();
        }

        private void complete(bool announce = true)
        {
            var finished = session!;
            metronome?.Stop();
            session = null;
            Completed = finished;
            unlockInputSoon();

            // Only a test that was just run is saved: results shown from history already are.
            string saved = announce ? save(finished) : string.Empty;

            setupMessage.Text = string.Empty;
            results.Child = new FillFlowContainer
            {
                RelativeSizeAxes = Axes.X,
                AutoSizeAxes = Axes.Y,
                Direction = FillDirection.Vertical,
                Spacing = new osuTK.Vector2(0, 32),
                Children = new Drawable[]
                {
                    Results = new OffsetResults(finished),
                    new SpriteText { Text = saved, Font = OffbeatFont.Sans(OffbeatFont.LABEL), Colour = OffbeatColours.MUTED },
                    new OffbeatButton("Test again", showSetup),
                },
            };

            setup.FadeOut(TRANSITION_MS);
            running.FadeOut(TRANSITION_MS);
            results.FadeIn(TRANSITION_MS);
            Scroll.ScrollToStart(false);

            if (announce)
                TestCompleted?.Invoke(finished);
        }

        /// <summary>Saves a finished test to the current profile. Returns a line saying where it went (or that it didn't).</summary>
        private string save(OffsetTestSession finished)
        {
            LastSaved = null;

            if (store?.IsAvailable != true)
                return "Not saved: progress isn't being saved this session.";

            try
            {
                var profile = picker?.Current ?? store.Current();
                LastSaved = store.Save(profile, finished, outputMonitor?.Refresh());
                reminder.Refresh();
                return store.IsTemporary ? $"Kept for this session only, in {profile.Name}." : $"Saved to {profile.Name}.";
            }
            catch (Exception e) when (e is Microsoft.Data.Sqlite.SqliteException or InvalidOperationException)
            {
                Logger.Error(e, "Couldn't save the offset result.");
                return "Couldn't save this result.";
            }
        }

        /// <summary>Finishes as if <paramref name="finished"/> had just been played: shown and saved. For tests.</summary>
        internal void FinishForTest(OffsetTestSession finished)
        {
            session = finished;
            complete();
        }

        private void showSetup()
        {
            results.FadeOut(TRANSITION_MS);
            setup.FadeIn(TRANSITION_MS);
            Scroll.ScrollToStart(false);
        }

        /// <summary>Shows the results for a finished session without running a test (for tests and the history screen).</summary>
        public void ShowResults(OffsetTestSession finished)
        {
            session = finished;
            complete(announce: false);
        }

        private void onMetronomeChanged(Metronome? replacement)
        {
            if (session != null)
                stop("The audio device changed, so the test was stopped. Start again on the new device.");
        }

        protected override void Update()
        {
            base.Update();

            if (session == null || metronome == null)
                return;

            long now = TimingClock.Now;

            // The beats either side of now, for the cue.
            if (metronome.TryGetNearestBeat(now, out long beat, out long beatTime))
            {
                long next = beatTime, previous = long.MinValue;

                if (beatTime < now)
                {
                    previous = beatTime;
                    metronome.TryGetBeatTime(beat + 1, out next);
                }
                else if (beat > 0)
                {
                    metronome.TryGetBeatTime(beat - 1, out previous);
                }

                cue.Show((next - now) / 1e6, previous == long.MinValue ? -1 : (now - previous) / 1e6);
            }
            else
            {
                cue.Clear();
            }

            status.Text = now < beat0Time ? "Get ready" : session.WarmUpRemaining > 0 ? "Warming up" : "Tap along";
            progressFill.Width = (float)session.Progress;
        }

        private void changeTempo(double delta)
        {
            bpm = Math.Clamp(bpm + delta, OffsetTestSession.MinBpmFor(mode.Current), OffsetTestSession.MaxBpmFor(mode.Current));
            showTempo();
        }

        private void showTempo() => tempo.Text = $"{bpm.ToString("0", invariant)} BPM";

        private static string describe(OffsetTestMode m) => m switch
        {
            OffsetTestMode.Audio => "Clicks only. How you play osu!, so this is the value to use. 60 to 120 BPM; use 60 with wireless headphones.",
            OffsetTestMode.Visual => "A silent approach circle. Shows how your display's latency shifts your timing.",
            _ => "Clicks and the approach circle together, like gameplay.",
        };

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

        private void lockInput()
        {
            shell?.InputLocked = true;
        }

        private void unlockInputSoon() => Scheduler.AddDelayed(() =>
        {
            if (shell != null && session == null)
                shell.InputLocked = false;
        }, unlock_delay_ms);

        public override bool OnExiting(ScreenExitEvent e)
        {
            // Stop straight away rather than after the exit fade: taps mustn't keep scoring on a screen that's leaving.
            if (session != null)
            {
                metronome?.Stop();
                session = null;
            }

            shell?.InputLocked = false;

            return base.OnExiting(e);
        }

        protected override void Dispose(bool isDisposing)
        {
            if (session != null)
                metronome?.Stop();

            timedInput.EventReceived -= onInput;
            metronomeHost.MetronomeChanged -= onMetronomeChanged;
            base.Dispose(isDisposing);
        }
    }
}
