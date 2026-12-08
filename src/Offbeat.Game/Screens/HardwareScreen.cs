using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Offbeat.Core.Hardware;
using Offbeat.Core.Input;
using Offbeat.Game.Audio;
using Offbeat.Game.Graphics;
using Offbeat.Game.Input;
using Offbeat.Game.Shell;
using osu.Framework.Allocation;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Graphics.Sprites;
using osu.Framework.Screens;
using TimingClock = Offbeat.Core.Timing.Clock;

namespace Offbeat.Game.Screens
{
    /// <summary>
    /// Checks of the player's hardware: chatter and polling rate for each key and button, how many keys a keyboard reports
    /// at once, and how the latency of different inputs (keyboard, mouse, tablet) compares.
    /// </summary>
    public partial class HardwareScreen : OffbeatScreen
    {
        public const double BPM = 120;

        /// <summary>The latency comparison's length: long enough for two or three inputs.</summary>
        public static readonly TimeSpan COMPARISON_LENGTH = TimeSpan.FromSeconds(90);

        private const ushort vk_escape = 0x1B;
        private static readonly CultureInfo invariant = CultureInfo.InvariantCulture;

        public override string Title => "Hardware";

        [Resolved(CanBeNull = true)]
        private TimedInputPump? timedInput { get; set; }

        [Resolved(CanBeNull = true)]
        private MetronomeHost? metronomeHost { get; set; }

        [Resolved(CanBeNull = true)]
        private OffbeatShell? shell { get; set; }

        private readonly Dictionary<nint, string> deviceNames = new Dictionary<nint, string>();
        private TextFlowContainer keyTable = null!, comparisonTable = null!;
        private SpriteText rolloverNow = null!, rolloverMost = null!, comparisonStatus = null!;
        private OffbeatButton comparisonButton = null!;
        private Metronome? metronome;
        private long comparisonEnds;
        private double lastRefresh = double.NegativeInfinity;

        /// <summary>The key and button checks (for tests).</summary>
        public KeyCheck Keys { get; } = new KeyCheck();

        public RolloverCheck Rollover { get; } = new RolloverCheck();

        public DeviceComparison Comparison { get; } = new DeviceComparison();

        /// <summary>Whether the latency comparison is running.</summary>
        public bool Comparing { get; private set; }

        /// <summary>The lines in the key table and the comparison table, as shown (for tests).</summary>
        public IReadOnlyList<string> KeyLines => keyLines;

        public IReadOnlyList<string> ComparisonLines => comparisonLines;

        private readonly List<string> keyLines = new List<string>(), comparisonLines = new List<string>();

        /// <summary>The comparison's status line (for tests).</summary>
        public string ComparisonStatus => comparisonStatus.Text.ToString();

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
                    section("Keys and buttons",
                        "Press each key and button you play with 30 times or so, at any pace. A press straight after a release, far quicker than a finger "
                        + "can manage, is chatter: a worn or dirty switch counting one press as two. The polling rate is worked out from when presses arrive.",
                        keyTable = table(),
                        new OffbeatButton("Clear", () =>
                        {
                            Keys.Reset();
                            refresh(force: true);
                        }) { X = -16 }),
                    section("Rollover",
                        "Hold keys down one after another. If a key you press doesn't register, the keyboard can't report that many (or that combination) at once.",
                        rolloverNow = text(),
                        rolloverMost = text(),
                        new OffbeatButton("Reset", () =>
                        {
                            Rollover.Reset();
                            refresh(force: true);
                        }) { X = -16 }),
                    section("Input latency",
                        $"Tap along to the beat with one input (say your keyboard) for half a minute, then with another (your tablet pen, or mouse) for half a "
                        + "minute. You tap the same way with each, so the difference between them is the inputs' own. Esc stops.",
                        comparisonButton = new OffbeatButton("Start", toggleComparison, primary: true) { X = -16 },
                        comparisonStatus = text(),
                        comparisonTable = table()),
                },
            };

            refresh(force: true);
        }

        protected override void LoadComplete()
        {
            base.LoadComplete();
            timedInput?.EventReceived += onInput;
            metronomeHost?.MetronomeChanged += onMetronomeChanged;
        }

        /// <summary>Feeds an input event in (as the precise input pump does).</summary>
        public void Receive(TimedInputEvent e) => onInput(e);

        private void onInput(TimedInputEvent e)
        {
            nameOf(e.Device, !e.IsKey);

            // Rollover tracks releases throughout, so a key let go during the comparison isn't left "held".
            if (!Comparing || !e.IsPress)
                Rollover.Add(e);

            if (Comparing)
            {
                if (e.IsKey && e.IsPress && e.Code == vk_escape)
                {
                    stopComparison("Stopped.");
                    return;
                }

                if (metronome != null && e.Time <= comparisonEnds && metronome.TryGetNearestBeat(e.Time, out long beat, out long beatTime))
                    Comparison.Add(e, beat, beatTime, 60e9 / BPM);
                return; // taps for the comparison aren't key checks
            }

            Keys.Add(e);
        }

        private void toggleComparison()
        {
            if (Comparing)
            {
                stopComparison("Stopped.");
                return;
            }

            if (timedInput?.IsPrecise != true)
            {
                comparisonStatus.Text = "Precise input isn't available, so taps can't be timed. Restart Offbeat and try again.";
                return;
            }

            metronome = metronomeHost?.Metronome;
            if (metronome?.IsReady != true)
            {
                comparisonStatus.Text = "The audio clock isn't ready yet. Try again in a moment.";
                return;
            }

            Comparison.Reset();
            Keys.ForgetHeld();
            metronome.Volume = 1;
            metronome.Start(BPM, TimeSpan.FromSeconds(1), accentEvery: 4);
            comparisonEnds = TimingClock.Now + (long)COMPARISON_LENGTH.TotalMilliseconds * 1_000_000;
            Comparing = true;

            // Mouse buttons and pen taps are taps here: they mustn't press anything.
            shell?.InputLocked = true;
            comparisonButton.Text = "Stop";
            refresh(force: true);
        }

        private void stopComparison(string message)
        {
            metronome?.Stop();
            Comparing = false;
            Keys.ForgetHeld();

            // A moment before clicks work again, so the last tap of the run can't press anything.
            Scheduler.AddDelayed(() =>
            {
                if (!Comparing)
                    shell?.InputLocked = false;
            }, 500);
            comparisonButton.Text = "Start";
            comparisonStatus.Text = message;
            refresh(force: true);
        }

        private void onMetronomeChanged(Metronome? replacement)
        {
            if (Comparing)
                stopComparison("The audio device changed, so the comparison stopped.");
        }

        protected override void Update()
        {
            base.Update();

            if (Comparing && TimingClock.Now >= comparisonEnds)
                stopComparison("Done.");

            refresh(force: false);
        }

        private void refresh(bool force)
        {
            if (!force && Time.Current - lastRefresh < 100)
                return;
            lastRefresh = Time.Current;

            showKeys();

            rolloverNow.Text = Rollover.Held.Count == 0 ? "Held now: none" : "Held now: " + string.Join(" ", Rollover.Held.Select(h => KeyNames.Of(h.Code, h.ScanCode, false)));
            rolloverMost.Text = Rollover.MostHeld == 0
                ? "Most at once: –"
                : $"Most at once: {Rollover.MostHeld.ToString(invariant)} ({string.Join(" ", Rollover.MostHeldKeys.Select(k => KeyNames.Of(k.Code, k.ScanCode, false)))})";

            showComparison();
        }

        private void showKeys()
        {
            // Nothing new is taken in during the comparison: leave the table be.
            if (Comparing && keyLines.Count > 0)
                return;

            var lines = new List<string>();
            var keys = Keys.Keys;
            if (keys.Count == 0)
                lines.Add("Nothing pressed yet.");

            var polling = Keys.Polling;
            foreach (var group in keys.GroupBy(k => k.Device))
            {
                var estimate = polling.TryGetValue(group.Key, out var p) ? p : default;
                string rate = group.Key == 0 ? "sent by software, so no polling rate"
                    : !estimate.IsEnough ? $"polling: keep pressing ({estimate.Gaps.ToString(invariant)} of {PollingEstimate.MIN_GAPS.ToString(invariant)})"
                    : estimate.Hz is double hz ? $"polling about {hz.ToString("0", invariant)} Hz"
                    : "polling: too uneven to tell";
                lines.Add($"{nameOf(group.Key, group.First().IsButton)} · {rate}");

                foreach (var key in group)
                {
                    string chatter = key.Chatter == 0 ? "no chatter" : $"chatter on {key.Chatter.ToString(invariant)} of {key.Presses.ToString(invariant)} presses";
                    string gap = key.ShortestGapNanos is long g ? $", quickest re-press {(g / 1e6).ToString("0.0", invariant)} ms" : string.Empty;
                    lines.Add($"    {KeyNames.Of(key.Code, key.ScanCode, key.IsButton)}: {key.Presses.ToString(invariant)} presses, {chatter}{gap}");
                }
            }

            show(keyTable, keyLines, lines);
        }

        private void showComparison()
        {
            if (Comparing)
            {
                long left = Math.Max(0, comparisonEnds - TimingClock.Now) / 1_000_000_000;
                comparisonStatus.Text = $"{left.ToString(invariant)} s left. Switch inputs halfway.";
            }

            var lines = new List<string>();
            var inputs = Comparison.Inputs;
            var reference = inputs.FirstOrDefault(i => i.Stats.Count >= DeviceComparison.MIN_TAPS);
            foreach (var input in inputs)
            {
                string name = inputName(input);
                if (input.Stats.Count < DeviceComparison.MIN_TAPS)
                {
                    lines.Add($"{name}: {input.Stats.Count.ToString(invariant)} taps (needs {DeviceComparison.MIN_TAPS.ToString(invariant)})");
                    continue;
                }

                string versus = reference != null && reference != input
                    ? $", {Math.Abs((input.Stats.MeanNanos - reference.Stats.MeanNanos) / 1e6).ToString("0.0", invariant)} ms "
                      + $"{(input.Stats.MeanNanos >= reference.Stats.MeanNanos ? "slower" : "quicker")} than {inputName(reference)}"
                    : string.Empty;
                lines.Add($"{name}: {input.Stats.Count.ToString(invariant)} taps, mean {(input.Stats.MeanNanos / 1e6).ToString("+0.0;-0.0;0.0", invariant)} ms, "
                          + $"UR {input.Stats.UnstableRate.ToString("0", invariant)}{versus}");
            }

            show(comparisonTable, comparisonLines, lines);
        }

        /// <summary>Injected input (device 0) can be keys and buttons at once: say which.</summary>
        private string inputName(DeviceTaps input) =>
            input.Device == 0 ? (input.IsButton ? "Software clicks" : "Software keys") : nameOf(input.Device, input.IsButton);

        /// <summary>Rebuilds a table only when its lines change: every rebuild makes a sprite per word.</summary>
        private static void show(TextFlowContainer table, List<string> shown, List<string> lines)
        {
            if (lines.SequenceEqual(shown))
                return;

            shown.Clear();
            shown.AddRange(lines);
            table.Clear();
            foreach (string text in lines)
                table.AddParagraph(text);
        }

        /// <summary>"Keyboard", "Mouse or pen", numbered when there's more than one of a kind.</summary>
        private string nameOf(nint device, bool button)
        {
            if (deviceNames.TryGetValue(device, out string? name))
                return name;

            if (device == 0)
                return "Software input";

            string kind = button ? "Mouse or pen" : "Keyboard";
            int same = deviceNames.Values.Count(n => n.StartsWith(kind, StringComparison.Ordinal));
            return deviceNames[device] = same == 0 ? kind : $"{kind} {(same + 1).ToString(invariant)}";
        }

        public override bool OnExiting(ScreenExitEvent e)
        {
            if (Comparing)
            {
                metronome?.Stop();
                Comparing = false;
            }

            shell?.InputLocked = false;
            return base.OnExiting(e);
        }

        protected override void Dispose(bool isDisposing)
        {
            timedInput?.EventReceived -= onInput;
            metronomeHost?.MetronomeChanged -= onMetronomeChanged;
            base.Dispose(isDisposing);
        }

        private static SpriteText text() => new SpriteText { Font = OffbeatFont.Sans(OffbeatFont.BODY), Colour = OffbeatColours.PAPER };

        private static TextFlowContainer table() => new TextFlowContainer(t =>
        {
            t.Font = OffbeatFont.Mono(OffbeatFont.BODY);
            t.Colour = OffbeatColours.PAPER;
        })
        {
            RelativeSizeAxes = Axes.X,
            AutoSizeAxes = Axes.Y,
        };

        private static FillFlowContainer section(string title, string explanation, params Drawable[] content)
        {
            var flow = new FillFlowContainer
            {
                RelativeSizeAxes = Axes.X,
                AutoSizeAxes = Axes.Y,
                Direction = FillDirection.Vertical,
                Spacing = new osuTK.Vector2(0, 12),
            };
            flow.Add(new SpriteText { Text = title, Font = OffbeatFont.Sans(OffbeatFont.LEAD), Colour = OffbeatColours.PAPER });
            flow.Add(new TextFlowContainer(t =>
            {
                t.Font = OffbeatFont.Sans(OffbeatFont.BODY);
                t.Colour = OffbeatColours.MUTED;
            })
            {
                Width = 720,
                AutoSizeAxes = Axes.Y,
                Text = explanation,
            });
            flow.AddRange(content);
            return flow;
        }
    }
}
