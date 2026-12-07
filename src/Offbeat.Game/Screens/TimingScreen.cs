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
        public override string Title => "Timing";

        [Resolved]
        private TimedInputPump timedInput { get; set; } = null!;

        [Resolved]
        private MetronomeHost metronome { get; set; } = null!;

        private Stat clockResolution = null!, clockCost = null!;
        private Stat inputQueued = null!, inputDropped = null!, inputGc = null!;
        private Stat audioRate = null!, audioDrift = null!, audioError = null!;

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
                    row(audioRate = new Stat("Audio rate"), audioDrift = new Stat("Device drift"), audioError = new Stat("Worst clock error")),
                },
            };
        }

        protected override void LoadComplete()
        {
            base.LoadComplete();

            // Measuring the clock spins for a moment: keep it off the update thread.
            Task.Run(() => ClockStats.MeasureClock()).ContinueWith(t => Schedule(() =>
            {
                clockResolution.Value = $"{t.Result.MinStepNanos} ns";
                clockCost.Value = $"{t.Result.CallCostNanos:0} ns";
            }), TaskScheduler.Default);
        }

        protected override void Update()
        {
            base.Update();

            var input = timedInput.Stats;
            inputQueued.Value = input.Queued.ToString(CultureInfo.InvariantCulture);
            inputDropped.Value = input.Dropped.ToString(CultureInfo.InvariantCulture);
            inputGc.Value = input.GcDuringWait.ToString(CultureInfo.InvariantCulture);

            var current = metronome.Metronome;
            if (current?.IsReady != true)
            {
                audioRate.Value = audioDrift.Value = audioError.Value = current == null ? "Unavailable" : "Starting";
                return;
            }

            var audio = current.Stats;
            audioRate.Value = $"{audio.MeasuredSampleRate:0.00} Hz";
            audioDrift.Value = $"{(audio.MeasuredSampleRate / audio.SampleRate - 1) * 1e6:+0.0;-0.0} ppm";
            audioError.Value = $"{audio.WorstErrorNanos / 1e6:0.00} ms";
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
