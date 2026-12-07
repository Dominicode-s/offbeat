using System.Globalization;
using System.Threading.Tasks;
using Offbeat.Core.Timing;
using Offbeat.Game.Audio;
using Offbeat.Game.Debug;
using Offbeat.Game.Graphics;
using Offbeat.Game.Input;
using osu.Framework.Allocation;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Graphics.Sprites;
using osu.Framework.Platform;

namespace Offbeat.Game.Screens
{
    /// <summary>
    /// The debug timing screen: live health of the clock, threads, precise input and the audio clock, the recent input
    /// log, and the 120 BPM tap test that checks the whole chain end to end.
    /// </summary>
    public partial class TimingScreen : OffbeatScreen
    {
        /// <summary>
        /// Figures refresh at 10 Hz, not every frame: formatting allocates, and this screen reports GC effects on input
        /// timing, so it mustn't create a steady stream of garbage itself.
        /// </summary>
        private const double refresh_interval_ms = 100;

        private const float column_gap = 64;

        private static readonly CultureInfo invariant = CultureInfo.InvariantCulture;

        public override string Title => "Timing";

        [Resolved]
        private TimedInputPump timedInput { get; set; } = null!;

        [Resolved]
        private MetronomeHost metronome { get; set; } = null!;

        [Resolved]
        private GameHost host { get; set; } = null!;

        private Stat clockResolution = null!, clockCost = null!;
        private Stat updateRate = null!, drawRate = null!, audioThreadRate = null!, updateFrameTime = null!, updateJitter = null!;
        private Stat pressJitter = null!;

        // Update frame times (ms) over the last few seconds, and the times of recent key presses: for jitter figures.
        private readonly double[] frameTimes = new double[240];
        private int frameIndex, frameCount;
        private readonly long[] pressTimes = new long[17];
        private int pressIndex, pressCount;
        private Stat inputQueued = null!, inputDropped = null!, inputGc = null!, inputRestored = null!;
        private Stat audioRate = null!, audioDrift = null!, audioBias = null!, audioJitter = null!, audioBuffered = null!, audioResets = null!;
        private double lastRefresh = double.NegativeInfinity;

        [BackgroundDependencyLoader]
        private void load()
        {
            Body.Child = new GridContainer
            {
                RelativeSizeAxes = Axes.X,
                AutoSizeAxes = Axes.Y,
                ColumnDimensions = new[] { new Dimension(GridSizeMode.Relative, 0.45f), new Dimension(GridSizeMode.Absolute, column_gap), new Dimension() },
                RowDimensions = new[] { new Dimension(GridSizeMode.AutoSize) },
                Content = new[]
                {
                    new Drawable[]
                    {
                        new FillFlowContainer
                        {
                            RelativeSizeAxes = Axes.X,
                            AutoSizeAxes = Axes.Y,
                            Direction = FillDirection.Vertical,
                            Spacing = new osuTK.Vector2(0, 32),
                            Children = new Drawable[]
                            {
                                section("Clock", clockResolution = new Stat("Resolution"), clockCost = new Stat("Read cost")),
                                section("Threads", updateRate = new Stat("Update"), drawRate = new Stat("Draw"), audioThreadRate = new Stat("Audio"),
                                    updateFrameTime = new Stat("Update frame"), updateJitter = new Stat("Frame jitter")),
                                section("Input", inputQueued = new Stat("Events"), inputDropped = new Stat("Dropped"), inputGc = new Stat("Possibly late (GC)"),
                                    inputRestored = new Stat("Registration restored"), pressJitter = new Stat("Press interval jitter")),
                                section("Audio clock", audioRate = new Stat("Rate"), audioDrift = new Stat("Drift"), audioBuffered = new Stat("Buffered")),
                                section(null, audioBias = new Stat("Worst bias"), audioJitter = new Stat("Worst read"), audioResets = new Stat("Resets")),
                            },
                        },
                        Empty(),
                        new FillFlowContainer
                        {
                            RelativeSizeAxes = Axes.X,
                            AutoSizeAxes = Axes.Y,
                            Direction = FillDirection.Vertical,
                            Spacing = new osuTK.Vector2(0, 40),
                            Children = new Drawable[] { new TapTestPanel(), new InputLog() },
                        },
                    },
                },
            };
        }

        protected override void LoadComplete()
        {
            base.LoadComplete();
            timedInput.EventReceived += onInput;

            // Measuring the clock spins for a moment: keep it off the update thread.
            Task.Run(() => ClockStats.MeasureClock()).ContinueWith(t => Schedule(() =>
            {
                if (!t.IsCompletedSuccessfully)
                {
                    clockResolution.Value = clockCost.Value = "Unavailable";
                    return;
                }

                clockResolution.Value = $"{t.Result.MinStepNanos.ToString(invariant)} ns";
                clockCost.Value = $"{t.Result.CallCostNanos.ToString("0", invariant)} ns";
            }), TaskScheduler.Default);
        }

        private void onInput(Core.Input.TimedInputEvent e)
        {
            if (e.Kind != Core.Input.InputKind.KeyDown)
                return;

            pressTimes[pressIndex] = e.Time;
            pressIndex = (pressIndex + 1) % pressTimes.Length;
            pressCount = System.Math.Min(pressCount + 1, pressTimes.Length);
        }

        protected override void Update()
        {
            base.Update();

            frameTimes[frameIndex] = Time.Elapsed;
            frameIndex = (frameIndex + 1) % frameTimes.Length;
            frameCount = System.Math.Min(frameCount + 1, frameTimes.Length);

            if (Time.Current - lastRefresh < refresh_interval_ms)
                return;

            lastRefresh = Time.Current;

            var (frameMean, frameSd) = meanAndSd(frameTimes, frameCount);
            updateFrameTime.Value = frameMean.ToString("0.00", invariant) + " ms";
            updateJitter.Value = frameSd.ToString("0.00", invariant) + " ms";
            pressJitter.Value = pressIntervalJitter();

            updateRate.Value = hertz(host.UpdateThread.Clock.FramesPerSecond);
            drawRate.Value = hertz(host.DrawThread.Clock.FramesPerSecond);
            audioThreadRate.Value = hertz(host.AudioThread.Clock.FramesPerSecond);

            var input = timedInput.Stats;
            inputQueued.Value = input.Queued.ToString(invariant);
            inputDropped.Value = input.Dropped.ToString(invariant);
            inputGc.Value = input.GcDuringWait.ToString(invariant);
            inputRestored.Value = input.RegistrationsRestored.ToString(invariant);

            var current = metronome.Metronome;
            if (current?.IsReady != true)
            {
                string state = current == null ? "Unavailable" : "Starting";
                audioRate.Value = audioDrift.Value = audioBias.Value = audioJitter.Value = audioBuffered.Value = audioResets.Value = state;
                return;
            }

            var audio = current.Stats;
            audioRate.Value = audio.MeasuredSampleRate.ToString("0.00", invariant) + " Hz";
            audioDrift.Value = ((audio.MeasuredSampleRate / audio.SampleRate - 1) * 1e6).ToString("+0.0;-0.0", invariant) + " ppm";
            audioBuffered.Value = audio.BufferedMs.ToString("0.0", invariant) + " ms";
            audioBias.Value = (audio.WorstBiasNanos / 1e6).ToString("0.00", invariant) + " ms";
            audioJitter.Value = (audio.WorstReadErrorNanos / 1e6).ToString("0.00", invariant) + " ms";
            audioResets.Value = audio.Resets.ToString(invariant);
        }

        /// <summary>
        /// Spread of the intervals between the last 16 key presses. Tapping steadily (e.g. in the tap test), this is the
        /// combined jitter of the player and the input chain.
        /// </summary>
        private string pressIntervalJitter()
        {
            if (pressCount < 3)
                return "–";

            var intervals = new double[pressCount - 1];
            for (int i = 0; i < intervals.Length; i++)
            {
                int newer = ((pressIndex - 1 - i) % pressTimes.Length + pressTimes.Length) % pressTimes.Length;
                int older = (newer - 1 + pressTimes.Length) % pressTimes.Length;
                intervals[i] = (pressTimes[newer] - pressTimes[older]) / 1e6;
            }

            return meanAndSd(intervals, intervals.Length).Sd.ToString("0.00", invariant) + " ms";
        }

        private static (double Mean, double Sd) meanAndSd(double[] values, int count)
        {
            if (count == 0)
                return (0, 0);

            double sum = 0;
            for (int i = 0; i < count; i++)
                sum += values[i];
            double mean = sum / count;

            double squares = 0;
            for (int i = 0; i < count; i++)
                squares += (values[i] - mean) * (values[i] - mean);

            return (mean, System.Math.Sqrt(squares / count));
        }

        protected override void Dispose(bool isDisposing)
        {
            timedInput.EventReceived -= onInput;
            base.Dispose(isDisposing);
        }

        private static string hertz(double fps) => fps.ToString("0", invariant) + " Hz";

        private static FillFlowContainer section(string? heading, params Drawable[] stats)
        {
            var flow = new FillFlowContainer
            {
                RelativeSizeAxes = Axes.X,
                AutoSizeAxes = Axes.Y,
                Direction = FillDirection.Vertical,
                Spacing = new osuTK.Vector2(0, 12),
            };

            if (heading != null)
                flow.Add(new SpriteText { Text = heading, Font = OffbeatFont.Sans(OffbeatFont.BODY, FontWeight.Medium), Colour = OffbeatColours.PAPER });

            flow.Add(new FillFlowContainer
            {
                RelativeSizeAxes = Axes.X,
                AutoSizeAxes = Axes.Y,
                Direction = FillDirection.Full,
                Spacing = new osuTK.Vector2(40, 16),
                Children = stats,
            });

            return flow;
        }
    }
}
