using System;
using System.Collections.Generic;
using System.Globalization;
using Offbeat.Core.Input;
using Offbeat.Core.Scoring;
using Offbeat.Game.Audio;
using Offbeat.Game.Graphics;
using Offbeat.Game.Input;
using osu.Framework.Allocation;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Graphics.Sprites;
using TimingClock = Offbeat.Core.Timing.Clock;

namespace Offbeat.Game.Debug
{
    /// <summary>
    /// The timing core's end-to-end check from the plan: tap along to a 120 BPM click for 60 seconds. Repeat runs on
    /// the same hardware should agree: their means within ~3 ms of each other.
    /// </summary>
    /// <remarks>
    /// Keyboard keys count as taps (mouse clicks don't, so clicking the UI never scores). Taps are judged against the
    /// metronome's beat times, both in the same clock domain, so this exercises input, audio and their mapping together.
    /// Only runs that reach the end of the window with enough taps are compared.
    /// </remarks>
    public partial class TapTestPanel : CompositeDrawable
    {
        public const double BPM = 120;
        public const int WARM_UP_TAPS = 4;

        /// <summary>Beats in a run: 60 s at 120 BPM.</summary>
        public const int BEATS = 120;

        /// <summary>Counted taps a completed run needs to join the comparison (out of <see cref="BEATS"/> − warm-up = 116).</summary>
        public const int MIN_RUN_TAPS = 60;

        public static readonly TimeSpan DURATION = TimeSpan.FromSeconds(BEATS * 60 / BPM);
        private static readonly TimeSpan lead_in = TimeSpan.FromSeconds(1);
        private static readonly CultureInfo invariant = CultureInfo.InvariantCulture;

        [Resolved]
        private TimedInputPump timedInput { get; set; } = null!;

        [Resolved]
        private MetronomeHost metronomeHost { get; set; } = null!;

        private readonly List<HitErrorStats> runs = new List<HitErrorStats>();

        private OffbeatButton startButton = null!;
        private TextFlowContainer status = null!;
        private Stat mean = null!, taps = null!, median = null!, unstableRate = null!, range = null!;
        private TextFlowContainer history = null!;

        private Metronome? metronome;
        private TapSession? session;
        private long endTime;
        private double lastRefresh;
        private int shownCount = -1;
        private string statusText = string.Empty;

        public bool IsRunning => session != null;

        /// <summary>The line of guidance or progress under the button.</summary>
        public string StatusText
        {
            get => statusText;
            private set
            {
                // TextFlowContainer rebuilds a sprite per word on every set: only when it actually changes.
                if (value == statusText)
                    return;

                statusText = value;
                status.Text = value;
            }
        }

        /// <summary>Completed runs, oldest first.</summary>
        public IReadOnlyList<HitErrorStats> Runs => runs;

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
                        RelativeSizeAxes = Axes.X,
                        AutoSizeAxes = Axes.Y,
                        Direction = FillDirection.Vertical,
                        Spacing = new osuTK.Vector2(0, 12),
                        Children = new Drawable[]
                        {
                            new SpriteText { Text = "Tap test", Font = OffbeatFont.Sans(OffbeatFont.BODY, FontWeight.Medium), Colour = OffbeatColours.PAPER },
                            status = new TextFlowContainer(t =>
                            {
                                t.Font = OffbeatFont.Sans(OffbeatFont.BODY);
                                t.Colour = OffbeatColours.MUTED;
                            })
                            {
                                RelativeSizeAxes = Axes.X,
                                AutoSizeAxes = Axes.Y,
                                LineSpacing = Paragraph.LINE_SPACING,
                            },
                            startButton = new OffbeatButton("Start tap test", toggle, primary: true),
                        },
                    },
                    mean = new Stat("Mean (positive is late)", OffbeatFont.FIGURE),
                    new FillFlowContainer
                    {
                        AutoSizeAxes = Axes.Both,
                        Direction = FillDirection.Horizontal,
                        Spacing = new osuTK.Vector2(40, 0),
                        Children = new Drawable[]
                        {
                            taps = new Stat("Taps"),
                            median = new Stat("Median"),
                            unstableRate = new Stat("Unstable rate"),
                            range = new Stat("Range of run means"),
                        },
                    },
                    history = new TextFlowContainer(t =>
                    {
                        t.Font = OffbeatFont.Mono(OffbeatFont.BODY);
                        t.Colour = OffbeatColours.MUTED;
                    })
                    {
                        RelativeSizeAxes = Axes.X,
                        AutoSizeAxes = Axes.Y,
                    },
                },
            };

            StatusText = $"Tap any key on every click for {DURATION.TotalSeconds.ToString(invariant)} s at {BPM.ToString(invariant)} BPM. "
                         + $"The first {WARM_UP_TAPS.ToString(invariant)} taps are a warm-up.";
        }

        protected override void LoadComplete()
        {
            base.LoadComplete();
            timedInput.EventReceived += onInput;
            metronomeHost.MetronomeChanged += onMetronomeChanged;
        }

        private void toggle()
        {
            if (IsRunning)
                abort("Stopped. Runs only count when they reach the end.");
            else
                start();
        }

        private void start()
        {
            metronome = metronomeHost.Metronome;

            if (metronome?.IsReady != true)
            {
                StatusText = "The audio clock isn't ready yet. Try again in a moment.";
                return;
            }

            metronome.Volume = 1;
            metronome.Start(BPM, lead_in, accentEvery: 4);

            // Exactly BEATS beats (0 to BEATS − 1). The window closes half a beat after the last one, so a late tap on it
            // still counts and a tap nearer the beat after doesn't.
            if (!metronome.TryGetBeatTime(BEATS - 1, out long lastBeat))
            {
                metronome.Stop();
                StatusText = "The audio clock isn't ready yet. Try again in a moment.";
                return;
            }

            session = new TapSession(WARM_UP_TAPS);
            endTime = lastBeat + (long)(30e9 / BPM);
            shownCount = -1;

            startButton.Text = "Stop";
            startButton.Primary = true;
            mean.Highlighted = false;
        }

        private void complete()
        {
            metronome?.Stop();
            var stats = session!.Stats;
            session = null;

            if (stats.Count >= MIN_RUN_TAPS)
            {
                runs.Add(stats);
                showHistory();
                StatusText = runs.Count > 1
                    ? "Run it again to see how consistent the means are."
                    : "Run it a few more times: on the same setup the means should agree within a few milliseconds.";
            }
            else
            {
                StatusText = $"Only {stats.Count.ToString(invariant)} taps counted (needs {MIN_RUN_TAPS.ToString(invariant)}), so this run isn't compared.";
            }

            showIdle();
        }

        private void abort(string reason)
        {
            metronome?.Stop();
            session = null;
            StatusText = reason;
            showIdle();
        }

        private void showIdle()
        {
            startButton.Text = "Start tap test";
            // Once a result is shown it carries the accent; the button steps back.
            mean.Highlighted = runs.Count > 0;
            startButton.Primary = runs.Count == 0;
            refresh(force: true);
        }

        private void onMetronomeChanged(Metronome? replacement)
        {
            if (session != null)
                abort("The audio device changed, so this run was discarded.");
        }

        private void onInput(TimedInputEvent e)
        {
            if (session == null || metronome == null || e.Kind != InputKind.KeyDown || e.Time > endTime)
                return;

            if (metronome.TryGetNearestBeat(e.Time, out long beat, out long beatTime))
                session.Add(e.Time, beat, beatTime, 60e9 / BPM);
        }

        protected override void Update()
        {
            base.Update();

            // Input for this frame has already been delivered (the pump updates before screens).
            if (session != null && TimingClock.Now >= endTime)
                complete();

            refresh(force: false);
        }

        private void refresh(bool force)
        {
            if (!force && Time.Current - lastRefresh < 100)
                return;

            lastRefresh = Time.Current;

            if (session != null)
            {
                long remaining = Math.Max(0, endTime - TimingClock.Now) / 1_000_000_000;
                StatusText = session.WarmUpRemaining > 0
                    ? $"Warming up: {session.WarmUpRemaining.ToString(invariant)} more taps."
                    : $"{remaining.ToString(invariant)} s left.";
            }

            var stats = session?.Stats ?? (runs.Count > 0 ? runs[^1] : default);
            if (stats.Count == shownCount && !force)
                return;

            shownCount = stats.Count;
            taps.Value = stats.Count.ToString(invariant);

            if (stats.Count == 0)
            {
                mean.Value = median.Value = unstableRate.Value = "–";
            }
            else
            {
                mean.Value = milliseconds(stats.MeanNanos);
                median.Value = milliseconds(stats.MedianNanos);
                unstableRate.Value = stats.UnstableRate.ToString("0.0", invariant);
            }

            range.Value = runs.Count < 2 ? "–" : milliseconds(RunComparison.RangeOfMeansNanos(runs), signed: false);
        }

        /// <summary>The last few runs (the range above covers them all), so the screen never overflows.</summary>
        private void showHistory()
        {
            const int shown = 5;
            history.Clear();

            for (int i = Math.Max(0, runs.Count - shown); i < runs.Count; i++)
                history.AddParagraph(describe(i + 1, runs[i]));
        }

        private static string describe(int run, HitErrorStats stats) =>
            $"Run {run.ToString(invariant)}   mean {milliseconds(stats.MeanNanos)}   UR {stats.UnstableRate.ToString("0.0", invariant)}   {stats.Count.ToString(invariant)} taps";

        private static string milliseconds(double nanos, bool signed = true) =>
            (nanos / 1e6).ToString(signed ? "+0.0;-0.0;0.0" : "0.0", invariant) + " ms";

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
