using System;
using System.Globalization;
using Offbeat.Core.Input;
using Offbeat.Core.Scoring;
using Offbeat.Game.Audio;
using Offbeat.Game.Graphics;
using Offbeat.Game.Input;
using Offbeat.Game.Offset;
using osu.Framework.Allocation;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Graphics.Shapes;
using osu.Framework.Graphics.Sprites;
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

        private FillFlowContainer setup = null!;
        private Container running = null!;
        private Choice<OffsetTestMode> mode = null!;
        private SpriteText modeDescription = null!, tempo = null!, status = null!, setupMessage = null!;
        private Box progressFill = null!;
        private ApproachCue cue = null!;

        private double bpm = OffsetTestSession.DEFAULT_BPM;
        private Metronome? metronome;
        private OffsetTestSession? session;

        /// <summary>The session in progress, if any.</summary>
        public OffsetTestSession? Session => session;

        /// <summary>The last completed session (for the results screen).</summary>
        public OffsetTestSession? Completed { get; private set; }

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
                            setupMessage = new SpriteText { Font = OffbeatFont.Sans(OffbeatFont.BODY), Colour = OffbeatColours.HIT_50 },
                        },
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

            mode.Changed += m => modeDescription.Text = describe(m);
            modeDescription.Text = describe(mode.Current);
            showTempo();
        }

        protected override void LoadComplete()
        {
            base.LoadComplete();
            timedInput.EventReceived += onInput;
            metronomeHost.MetronomeChanged += onMetronomeChanged;
        }

        /// <summary>Starts a test with the current settings. Public for tests.</summary>
        public void StartTest(OffsetTestMode testMode, double testBpm)
        {
            mode.Current = testMode;
            bpm = testBpm;
            showTempo();
            start();
        }

        private void start()
        {
            setupMessage.Text = string.Empty;
            metronome = metronomeHost.Metronome;

            if (metronome?.IsReady != true)
            {
                setupMessage.Text = "The audio clock isn't ready yet. Try again in a moment.";
                return;
            }

            session = new OffsetTestSession(mode.Current, bpm);
            metronome.Volume = session.Mode == OffsetTestMode.Visual ? 0 : 1;
            metronome.Start(bpm, lead_in, accentEvery: 4);

            cue.Alpha = session.Mode == OffsetTestMode.Audio ? 0 : 1;
            status.Text = "Get ready";
            progressFill.Width = 0;
            setup.FadeOut(TRANSITION_MS);
            running.FadeIn(TRANSITION_MS);
        }

        private void stop(string? message)
        {
            metronome?.Stop();
            session = null;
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

        private void complete()
        {
            var finished = session!;
            metronome?.Stop();
            session = null;
            Completed = finished;

            var stats = finished.Analysis.Stats;
            setupMessage.Text = string.Empty;
            running.FadeOut(TRANSITION_MS);
            setup.FadeIn(TRANSITION_MS);
            TestCompleted?.Invoke(finished);

            // Until the results screen (#10) lands, a plain summary.
            setupMessage.Colour = OffbeatColours.PAPER;
            setupMessage.Text = $"Mean {(stats.MeanNanos / 1e6).ToString("+0.0;-0.0;0.0", invariant)} ms (positive is late), "
                                + $"UR {stats.UnstableRate.ToString("0", invariant)}, {stats.Count.ToString(invariant)} taps.";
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

            // The next beat that hasn't sounded yet, for the cue.
            if (metronome.TryGetNearestBeat(now, out long beat, out long beatTime))
            {
                if (beatTime < now)
                    metronome.TryGetBeatTime(beat + 1, out beatTime);
                cue.Show((beatTime - now) / 1e6);
            }

            status.Text = session.WarmUpRemaining > 0 ? "Warming up" : "Tap along";
            progressFill.Width = (float)session.Progress;
        }

        private void changeTempo(double delta)
        {
            bpm = Math.Clamp(bpm + delta, OffsetTestSession.MIN_BPM, OffsetTestSession.MAX_BPM);
            showTempo();
        }

        private void showTempo() => tempo.Text = $"{bpm.ToString("0", invariant)} BPM";

        private static string describe(OffsetTestMode m) => m switch
        {
            OffsetTestMode.Audio => "Clicks only. How you play osu!, so this is the value to use.",
            OffsetTestMode.Visual => "A silent approach circle. Measures your display and input latency.",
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
