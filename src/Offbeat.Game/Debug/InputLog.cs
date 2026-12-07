using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Offbeat.Core.Input;
using Offbeat.Game.Graphics;
using Offbeat.Game.Input;
using osu.Framework.Allocation;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Graphics.Sprites;

namespace Offbeat.Game.Debug
{
    /// <summary>The most recent precise input events, with the gap since the previous one and any timing caveats.</summary>
    public partial class InputLog : CompositeDrawable
    {
        private const int lines = 8;
        private static readonly CultureInfo invariant = CultureInfo.InvariantCulture;

        [Resolved]
        private TimedInputPump timedInput { get; set; } = null!;

        private readonly Queue<TimedInputEvent> recent = new Queue<TimedInputEvent>();
        private readonly SpriteText[] rows = new SpriteText[lines];
        private bool dirty;
        private double lastRefresh;

        [BackgroundDependencyLoader]
        private void load()
        {
            AutoSizeAxes = Axes.Both;

            var flow = new FillFlowContainer
            {
                AutoSizeAxes = Axes.Both,
                Direction = FillDirection.Vertical,
                Spacing = new osuTK.Vector2(0, 4),
            };

            flow.Add(new SpriteText { Text = "Recent input", Font = OffbeatFont.Sans(OffbeatFont.LABEL), Colour = OffbeatColours.MUTED });

            for (int i = 0; i < lines; i++)
            {
                flow.Add(rows[i] = new SpriteText
                {
                    Font = OffbeatFont.Mono(OffbeatFont.BODY),
                    Colour = OffbeatColours.PAPER,
                    Alpha = 1f - i * 0.1f,
                });
            }

            InternalChild = flow;
        }

        protected override void LoadComplete()
        {
            base.LoadComplete();
            timedInput.EventReceived += onInput;
        }

        private void onInput(TimedInputEvent e)
        {
            recent.Enqueue(e);
            while (recent.Count > lines)
                recent.Dequeue();
            dirty = true;
        }

        protected override void Update()
        {
            base.Update();

            if (!dirty || Time.Current - lastRefresh < 100)
                return;

            dirty = false;
            lastRefresh = Time.Current;

            var events = recent.ToArray();
            for (int i = 0; i < lines; i++)
            {
                int index = events.Length - 1 - i;
                rows[i].Text = index >= 0 ? describe(events[index], index > 0 ? events[index - 1].Time : 0) : string.Empty;
            }

        }

        private static string describe(TimedInputEvent e, long previous)
        {
            var text = new StringBuilder();
            text.Append(e.Kind switch
            {
                InputKind.KeyDown => "key down   ",
                InputKind.KeyUp => "key up     ",
                InputKind.ButtonDown => "button down",
                _ => "button up  ",
            });

            text.Append(e.IsKey ? $"  vk {e.Code.ToString("X2", invariant)} sc {e.ScanCode.ToString("X4", invariant)}" : $"  {(MouseButton)e.Code,-12}");

            if (previous > 0 && e.Time > previous)
                text.Append("  +").Append(((e.Time - previous) / 1e6).ToString("0.00", invariant)).Append(" ms");

            if ((e.Caveats & TimedInputCaveats.GcDuringWait) != 0)
                text.Append("  possibly late (GC)");
            if ((e.Caveats & TimedInputCaveats.SyntheticRelease) != 0)
                text.Append("  release was lost");

            return text.ToString();
        }

        protected override void Dispose(bool isDisposing)
        {
            timedInput.EventReceived -= onInput;
            base.Dispose(isDisposing);
        }
    }
}
