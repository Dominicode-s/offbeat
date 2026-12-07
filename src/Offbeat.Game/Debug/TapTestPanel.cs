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
    /// the same hardware should agree: the spread of their means should be under ~3 ms.
    /// </summary>
    /// <remarks>
    /// Any key or mouse button counts as a tap. Taps are judged against the metronome's beat times, both in the same
    /// clock domain, so this exercises input, audio and their mapping together.
    /// </remarks>
    public partial class TapTestPanel : CompositeDrawable
    {
        public const double BPM = 120;
        public const int WARM_UP_TAPS = 4;
        public static readonly TimeSpan DURATION = TimeSpan.FromSeconds(60);
        private static readonly TimeSpan lead_in = TimeSpan.FromSeconds(1);
        private static readonly CultureInfo invariant = CultureInfo.InvariantCulture;

        [Resolved]
        private TimedInputPump timedInput { get; set; } = null!;

        [Resolved]
        private MetronomeHost metronomeHost { get; set; } = null!;

        private readonly List<HitErrorStats> runs = new List<HitErrorStats>();

        private OffbeatButton startButton = null!;
        private TextFlowContainer status = null!;
        private Stat mean = null!, taps = null!, median = null!, unstableRate = null!, spread = null!;
        private TextFlowContainer history = null!;

        private Metronome? metronome;
        private TapSession? session;
        private long endTime;
        private double lastRefresh;
        private int shownCount = -1;

        public bool IsRunning => session != null;

        /// <summary>The line of guidance or progress under the button.</summary>
        public string StatusText
        {
            get => statusText;
            private set
            {
                statusText = value;
                status.Text = value;
            }
        }

        private string statusText = string.Empty;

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
                    startButton = new OffbeatButton("Start tap test", toggle, primary: true),
                    status = new TextFlowContainer(t =>
                    {
                        t.Font = OffbeatFont.Sans(OffbeatFont.BODY);
                        t.Colour = OffbeatColours.MUTED;
                    })
                    {
                        RelativeSizeAxes = Axes.X,
                        AutoSizeAxes = Axes.Y,
                        Text = $"Tap any key on every click for {DURATION.TotalSeconds.ToString(invariant)} s at {BPM.ToString(invariant)} BPM. The first {WARM_UP_TAPS} taps are a warm-up.",
                    },
                    mean = new Stat("Mean (positive is late)", OffbeatFont.FIGURE),
                    new FillFlowContainer
                    {
                        AutoSizeAxes = Axes.Both,
                        Direction = FillDirection.Horizontal,
                        Spacing = new osuTK.Vector2(64, 0),
                        Children = new Drawable[]
                        {
                            taps = new Stat("Taps"),
                            median = new Stat("Median"),
                            unstableRate = new Stat("Unstable rate"),
                            spread = new Stat("Spread of run means"),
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
        }

        protected override void LoadComplete()
        {
            base.LoadComplete();
            timedInput.EventReceived += onInput;
        }

        private void toggle()
        {
            if (IsRunning)
                finish();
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
            session = new TapSession(WARM_UP_TAPS);
            endTime = TimingClock.Now + (long)(lead_in + DURATION).TotalNanoseconds;
            shownCount = -1;

            startButton.Text = "Stop";
            mean.Highlighted = false;
        }

        private void finish()
        {
            metronome?.Stop();

            if (session != null && session.Stats.Count > 0)
            {
                runs.Add(session.Stats);
                history.AddParagraph(describe(runs.Count, session.Stats));
            }

            session = null;
            startButton.Text = "Start tap test";
            mean.Highlighted = runs.Count > 0;
            StatusText = runs.Count > 1
                ? "Run it again to see how consistent the means are."
                : "Run it a few more times: on the same setup the means should agree within a few milliseconds.";
            refresh(force: true);
        }

        private void onInput(TimedInputEvent e)
        {
            if (session == null || metronome == null || !e.IsPress)
                return;

            if (metronome.TryGetNearestBeat(e.Time, out long beat, out long beatTime))
                session.Add(e.Time, beat, beatTime, 60e9 / BPM);
        }

        protected override void Update()
        {
            base.Update();

            if (session != null && TimingClock.Now >= endTime)
                finish();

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

            spread.Value = runs.Count < 2 ? "–" : milliseconds(RunComparison.SpreadOfMeansNanos(runs), signed: false);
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
            base.Dispose(isDisposing);
        }
    }
}
