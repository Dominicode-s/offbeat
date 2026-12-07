using Offbeat.Game.Audio;
using Offbeat.Game.Graphics;
using Offbeat.Game.Input;
using osu.Framework.Allocation;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Graphics.Sprites;

namespace Offbeat.Game.Screens
{
    public partial class HomeScreen : OffbeatScreen
    {
        public override string Title => "Home";

        [Resolved]
        private TimedInputPump timedInput { get; set; } = null!;

        [Resolved]
        private MetronomeHost metronome { get; set; } = null!;

        private Stat inputStat = null!;
        private Stat audioStat = null!;

        [BackgroundDependencyLoader]
        private void load()
        {
            Body.Child = new FillFlowContainer
            {
                AutoSizeAxes = Axes.Both,
                Direction = FillDirection.Vertical,
                Spacing = new osuTK.Vector2(0, 40),
                Children = new Drawable[]
                {
                    new SpriteText
                    {
                        Text = "Find your offset, then train your timing.",
                        Font = OffbeatFont.Sans(OffbeatFont.LEAD),
                        Colour = OffbeatColours.MUTED,
                    },
                    new FillFlowContainer
                    {
                        AutoSizeAxes = Axes.Both,
                        Direction = FillDirection.Horizontal,
                        Spacing = new osuTK.Vector2(64, 0),
                        Children = new Drawable[]
                        {
                            inputStat = new Stat("Input"),
                            audioStat = new Stat("Audio clock"),
                        },
                    },
                },
            };
        }

        protected override void Update()
        {
            base.Update();

            inputStat.Value = timedInput.IsPrecise ? "Precise" : "Standard (no raw input)";

            var current = metronome.Metronome;
            audioStat.Value = current == null ? "Unavailable"
                : current.IsReady ? $"Locked, {current.SampleRate / 1000.0:0.#} kHz"
                : "Starting";
        }
    }
}
