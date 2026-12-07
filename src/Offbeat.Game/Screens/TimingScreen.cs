using System.Globalization;
using System.Threading.Tasks;
using Offbeat.Core.Timing;
using Offbeat.Game.Audio;
using Offbeat.Game.Graphics;
using Offbeat.Game.Input;
using osu.Framework.Allocation;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;

namespace Offbeat.Game.Screens
{
    /// <summary>Live figures from the timing core. Grows into the full debug screen in #6.</summary>
    public partial class TimingScreen : OffbeatScreen
    {
        /// <summary>
        /// Figures refresh at 10 Hz, not every frame: formatting allocates, and this screen reports GC effects on input
        /// timing, so it mustn't create a steady stream of garbage itself.
        /// </summary>
        private const double refresh_interval_ms = 100;

        private static readonly CultureInfo invariant = CultureInfo.InvariantCulture;

        public override string Title => "Timing";

        [Resolved]
        private TimedInputPump timedInput { get; set; } = null!;

        [Resolved]
        private MetronomeHost metronome { get; set; } = null!;

        private Stat clockResolution = null!, clockCost = null!;
        private Stat inputQueued = null!, inputDropped = null!, inputGc = null!;
        private Stat audioRate = null!, audioDrift = null!, audioBias = null!;
        private double lastRefresh = double.NegativeInfinity;

        [BackgroundDependencyLoader]
        private void load()
        {
            Body.Child = new FillFlowContainer
            {
                RelativeSizeAxes = Axes.X,
                AutoSizeAxes = Axes.Y,
                Direction = FillDirection.Vertical,
                Spacing = new osuTK.Vector2(0, 40),
                Children = new Drawable[]
                {
                    row(clockResolution = new Stat("Clock resolution"), clockCost = new Stat("Clock read cost")),
                    row(inputQueued = new Stat("Input events"), inputDropped = new Stat("Dropped"), inputGc = new Stat("Possibly late (GC)")),
                    row(audioRate = new Stat("Audio rate"), audioDrift = new Stat("Device drift"), audioBias = new Stat("Worst clock bias")),
                },
            };
        }

        protected override void LoadComplete()
        {
            base.LoadComplete();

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

        protected override void Update()
        {
            base.Update();

            if (Time.Current - lastRefresh < refresh_interval_ms)
                return;

            lastRefresh = Time.Current;

            var input = timedInput.Stats;
            inputQueued.Value = input.Queued.ToString(invariant);
            inputDropped.Value = input.Dropped.ToString(invariant);
            inputGc.Value = input.GcDuringWait.ToString(invariant);

            var current = metronome.Metronome;
            if (current?.IsReady != true)
            {
                audioRate.Value = audioDrift.Value = audioBias.Value = current == null ? "Unavailable" : "Starting";
                return;
            }

            var audio = current.Stats;
            audioRate.Value = audio.MeasuredSampleRate.ToString("0.00", invariant) + " Hz";
            audioDrift.Value = ((audio.MeasuredSampleRate / audio.SampleRate - 1) * 1e6).ToString("+0.0;-0.0", invariant) + " ppm";
            audioBias.Value = (audio.WorstBiasNanos / 1e6).ToString("0.00", invariant) + " ms";
        }

        private static FillFlowContainer row(params Drawable[] stats) => new FillFlowContainer
        {
            AutoSizeAxes = Axes.Both,
            Direction = FillDirection.Horizontal,
            Spacing = new osuTK.Vector2(64, 0),
            Children = stats,
        };
    }
}
