using Offbeat.Game.Audio;
using Offbeat.Game.Graphics;
using Offbeat.Game.Input;
using Offbeat.Game.Offset;
using Offbeat.Game.Store;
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

        [Resolved(CanBeNull = true)]
        private LocalDatabase? database { get; set; }

        /// <summary>The audio-output re-test reminder.</summary>
        public RetestReminder Reminder { get; private set; } = null!;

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
                    Reminder = new RetestReminder(),
                    new Updates.UpdatePanel(),
                    new TextFlowContainer(t =>
                    {
                        t.Font = OffbeatFont.Sans(OffbeatFont.BODY);
                        t.Colour = OffbeatColours.HIT_50;
                    })
                    {
                        Width = 640,
                        AutoSizeAxes = Axes.Y,
                        Text = database?.Problem ?? string.Empty,
                        Alpha = database?.Problem == null ? 0 : 1,
                    },
                },
            };
        }

        private (bool Precise, int AudioState, int SampleRate) shownState = (false, -1, 0);

        protected override void Update()
        {
            base.Update();

            var current = metronome.Metronome;
            var state = (timedInput.IsPrecise, current == null ? 0 : current.IsReady ? 2 : 1, current?.SampleRate ?? 0);

            // Only format when something changed: no garbage every frame.
            if (state == shownState)
                return;

            shownState = state;
            inputStat.Value = state.IsPrecise ? "Precise" : "Standard (no raw input)";
            audioStat.Value = state.Item2 switch
            {
                0 => "Unavailable",
                1 => "Starting",
                _ => $"Locked, {(state.Item3 / 1000.0).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)} kHz",
            };
        }
    }
}
