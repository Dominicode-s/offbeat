using System;
using System.Collections.Generic;
using System.Globalization;
using Offbeat.Core.Drills;
using Offbeat.Core.Input;
using Offbeat.Game.Audio;
using Offbeat.Game.Graphics;
using Offbeat.Game.Input;
using osu.Framework.Allocation;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Graphics.Sprites;
using TimingClock = Offbeat.Core.Timing.Clock;

namespace Offbeat.Game.Drills
{
    /// <summary>How a drill is played.</summary>
    /// <param name="OverallDifficulty">osu! OD for the hit windows.</param>
    /// <param name="Metronome">Clicks on every beat (the count-in always clicks).</param>
    /// <param name="HitSounds">A sound on every tap.</param>
    /// <param name="Keys">The tapping keys.</param>
    /// <param name="OffsetNanos">
    /// The player's audio offset (their offset test's mean hit error); 0 for none. Notes are both drawn and judged this much
    /// behind the sound card, so they reach the line as the click is heard, as in osu! with that offset set.
    /// </param>
    public sealed record DrillSettings(double OverallDifficulty, bool Metronome, bool HitSounds, DrillKeys Keys, long OffsetNanos = 0)
    {
        public static readonly DrillSettings DEFAULT = new DrillSettings(8, true, true, DrillKeys.DEFAULT);
    }

    /// <summary>
    /// Plays a drill: notes timed from the metronome's audio clock, taps judged on their precise input timestamps (never
    /// frame time), live combo, accuracy, unstable rate and tap rate.
    /// </summary>
    /// <remarks>
    /// The chart starts on the metronome's beat <see cref="COUNT_IN_BEATS"/>, after a count-in. Its origin is re-read from
    /// the audio clock every time it's used, so a long drill follows the sound card rather than drifting from it.
    /// </remarks>
    public partial class DrillPlayer : CompositeDrawable
    {
        public const int COUNT_IN_BEATS = 4;
        private const ushort vk_escape = 0x1B;
        private static readonly TimeSpan lead_in = TimeSpan.FromMilliseconds(500);
        private static readonly double finish_grace_ms = 300;
        private static readonly double ladder_pause_ms = 2000;

        [Resolved]
        private TimedInputPump timedInput { get; set; } = null!;

        [Resolved]
        private MetronomeHost metronomeHost { get; set; } = null!;

        private readonly List<DrillSetRun> sets = new List<DrillSetRun>();
        private readonly HitWindows windows;

        private Metronome? metronome;
        private DrillClock? clock;
        private DrillChart? chart;
        private DrillJudge? judge;
        private int set;
        private long lastTapTime = long.MinValue;
        private bool playing;

        // Speed tests: timed from the first tap, no metronome.
        private long? speedOrigin;

        private DrillLane lane = null!;
        private HitErrorBar errorBar = null!;
        private Stat combo = null!, accuracy = null!, unstableRate = null!, tapRate = null!;
        private Stat? ghostStat;
        private SpriteText status = null!, countIn = null!, drift = null!;
        private osu.Framework.Graphics.Shapes.Box progress = null!;
        private readonly RecentDrift recentDrift = new RecentDrift();
        private int? countInShown;
        private double? driftShown;

        public DrillPlayer(DrillSpec spec, DrillSettings settings)
        {
            Spec = spec ?? throw new ArgumentNullException(nameof(spec));
            Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            spec.Validate();
            windows = new HitWindows(settings.OverallDifficulty);
        }

        public DrillSpec Spec { get; }

        public DrillSettings Settings { get; }

        /// <summary>The chart being played, and its judge.</summary>
        public DrillJudge? Judge => judge;

        public bool IsSpeedTest => Spec is SpeedTestDrill;

        /// <summary>A run to race: where it stood at the same moment is shown alongside.</summary>
        public Ghost? Ghost { get; init; }

        /// <summary>How the race stands, as shown (for tests).</summary>
        public string? GhostReadout => ghostStat?.Value;

        /// <summary>The drift readout as shown (for tests).</summary>
        public string DriftReadout => drift?.Text.ToString() ?? string.Empty;

        /// <summary>The finished run, once it's over.</summary>
        public DrillRun? Run { get; private set; }

        /// <summary>Raised once, when the drill ends (finished or stopped).</summary>
        public event Action<DrillRun>? Finished;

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
                Spacing = new osuTK.Vector2(0, 32),
                Children = new Drawable[]
                {
                    new FillFlowContainer
                    {
                        AutoSizeAxes = Axes.Both,
                        Direction = FillDirection.Horizontal,
                        Spacing = new osuTK.Vector2(64, 0),
                        Children = new Drawable[]
                        {
                            combo = new Stat(IsSpeedTest ? "Taps" : "Combo", OffbeatFont.TITLE),
                            accuracy = new Stat(IsSpeedTest ? "Time" : "Accuracy", OffbeatFont.TITLE),
                            unstableRate = new Stat(IsSpeedTest ? "BPM (1/4)" : "Unstable rate", OffbeatFont.TITLE),
                            tapRate = new Stat("Taps per second", OffbeatFont.TITLE),
                        },
                    },
                    Ghost == null ? Empty() : ghostStat = new Stat($"Racing {Ghost.Label}"),
                    // The play field: the lane and the error bar on one raised surface (docs/design.md keeps surface for it).
                    new Container
                    {
                        RelativeSizeAxes = Axes.X,
                        AutoSizeAxes = Axes.Y,
                        Masking = true,
                        CornerRadius = 2,
                        Alpha = IsSpeedTest ? 0 : 1,
                        Children = new Drawable[]
                        {
                            new osu.Framework.Graphics.Shapes.Box { RelativeSizeAxes = Axes.Both, Colour = OffbeatColours.SURFACE },
                            new FillFlowContainer
                            {
                                RelativeSizeAxes = Axes.X,
                                AutoSizeAxes = Axes.Y,
                                Direction = FillDirection.Vertical,
                                Padding = new MarginPadding { Horizontal = 24, Top = 16, Bottom = 24 },
                                Spacing = new osuTK.Vector2(0, 8),
                                Children = new Drawable[]
                                {
                                    lane = new DrillLane(),
                                    errorBar = new HitErrorBar(windows) { Anchor = Anchor.TopCentre, Origin = Anchor.TopCentre },
                                    drift = new SpriteText
                                    {
                                        Anchor = Anchor.TopCentre,
                                        Origin = Anchor.TopCentre,
                                        Font = OffbeatFont.Sans(OffbeatFont.BODY),
                                        Colour = OffbeatColours.MUTED,
                                    },
                                },
                            },
                            // The count-in, big over the lane: the beats you'd otherwise have to count from the clicks.
                            countIn = new SpriteText
                            {
                                Anchor = Anchor.TopCentre,
                                Origin = Anchor.Centre,
                                Y = 16 + DrillLane.HEIGHT / 2,
                                Font = OffbeatFont.Mono(OffbeatFont.FIGURE),
                                // Muted: the first notes are already crossing the lane behind it.
                                Colour = OffbeatColours.MUTED,
                                Alpha = 0,
                            },
                            // How far through: a hairline along the bottom of the field.
                            new Container
                            {
                                RelativeSizeAxes = Axes.X,
                                Height = 2,
                                Anchor = Anchor.BottomLeft,
                                Origin = Anchor.BottomLeft,
                                Children = new Drawable[]
                                {
                                    new osu.Framework.Graphics.Shapes.Box { RelativeSizeAxes = Axes.Both, Colour = OffbeatColours.RULE },
                                    progress = new osu.Framework.Graphics.Shapes.Box { RelativeSizeAxes = Axes.Both, Width = 0, Colour = OffbeatColours.MUTED },
                                },
                            },
                        },
                    },
                    status = new SpriteText { Font = OffbeatFont.Sans(OffbeatFont.BODY), Colour = OffbeatColours.MUTED },
                },
            };
        }

        protected override void LoadComplete()
        {
            base.LoadComplete();
            timedInput.EventReceived += onInput;
            metronomeHost.MetronomeChanged += onMetronomeChanged;
        }

        /// <summary>Starts the drill.</summary>
        /// <returns>Why it can't start, or null if it has.</returns>
        public string? Start()
        {
            if (playing || Run != null)
                return "Already started.";

            if (!timedInput.IsPrecise)
                return "Precise input isn't available, so taps can't be judged. Restart Offbeat and try again.";

            if (IsSpeedTest)
            {
                playing = true;
                judge = new DrillJudge(chart = Spec.Generate(), windows);
                status.Text = "Start tapping when you're ready. Escape stops.";
                return null;
            }

            metronome = metronomeHost.Metronome;
            if (metronome?.IsReady != true)
                return "The audio clock isn't ready yet. Try again in a moment.";

            playing = true;
            startSet(0);
            return null;
        }

        /// <summary>Stops early. The run so far is kept.</summary>
        public void Stop() => finish(completed: false);

        private void startSet(int index)
        {
            set = index;
            chart = Spec is BpmLadderDrill ladder ? ladder.GenerateSet(index) : Spec.Generate();
            judge = new DrillJudge(chart, windows);
            clock = new DrillClock(metronome!, Settings.OffsetNanos);
            lastTapTime = long.MinValue;
            lane.Reset();
            errorBar.Clear();
            recentDrift.Clear();
            showDrift();
            progress.Width = 0; // a ladder's next set starts from nothing, not from the last set's full line

            metronome!.BeatVolume = 1; // the count-in always clicks
            metronome.Start(DrillRun.MetronomeBpm(Spec, index), lead_in, accentEvery: 4);

            status.Text = Spec is BpmLadderDrill l
                ? $"Set {(index + 1).ToString(CultureInfo.InvariantCulture)} · {l.SetBpm(index).ToString("0.#", CultureInfo.InvariantCulture)} BPM · Escape stops"
                : "Escape stops";
        }

        /// <summary>The chart time now, or null before the clock's ready.</summary>
        private bool tryGetOrigin(out long origin)
        {
            if (IsSpeedTest)
            {
                origin = speedOrigin ?? 0;
                return speedOrigin != null;
            }

            origin = 0;
            if (clock == null || !clock.TryGetChartTime(0, out long minusOrigin))
                return false;

            origin = -minusOrigin;
            return true;
        }

        private void onInput(TimedInputEvent e)
        {
            if (Run == null && e.Kind == InputKind.KeyDown && e.Code == vk_escape && (playing || sets.Count > 0))
            {
                Stop();
                return;
            }

            if (!playing || judge == null)
                return;

            if (Settings.Keys.Map(e) is not TapKey key)
                return;

            long time;

            if (IsSpeedTest)
            {
                speedOrigin ??= e.Time;
                time = Math.Max(e.Time - speedOrigin.Value, lastTapTime);
                lastTapTime = time;
            }
            else if (clock == null || !clock.TryGetTapTime(e.Time, out time))
            {
                return;
            }

            if (IsSpeedTest)
            {
                if (chart!.TimeLimitNanos is long limit && time > limit)
                    return;

                judge.Tap(new DrillTap(time, key));
                if (Settings.HitSounds)
                    metronomeHost.Metronome?.PlayHit();
                if (chart.TapTarget is int target && judge.Taps.Count >= target)
                    finish(completed: true);
                return;
            }

            var judgement = judge.Tap(new DrillTap(time, key));

            if (Settings.HitSounds)
                metronome?.PlayHit();

            if (judgement is { Result: not HitResult.Miss, OffsetNanos: long offset })
            {
                errorBar.Add(offset);
                errorBar.SetMean(judge.Stats.MeanErrorMs);
                recentDrift.Add(offset);
                showDrift();
            }
        }

        protected override void Update()
        {
            base.Update();

            if (!playing || judge == null || chart == null || !tryGetOrigin(out long origin))
                return;

            long now = TimingClock.Now - origin;

            if (IsSpeedTest)
            {
                updateSpeedTest(now);
                return;
            }

            // After the count-in, the metronome carries on only if wanted and only if it's in time with the notes.
            double beatNanos = 60e9 / DrillRun.MetronomeBpm(Spec, set);
            if ((!Settings.Metronome || DrillRun.Ramps(Spec) || now > chart.DurationNanos) && now > -beatNanos / 2)
                metronome!.BeatVolume = 0;

            lane.Show(chart, judge, now);
            showStats(judge.Snapshot(now), now);
            showCountIn(DrillFeedback.CountInBeat(now, beatNanos));
            progress.Width = DrillFeedback.Progress(now, chart.DurationNanos);

            if (judge.IsComplete || now > chart.DurationNanos + windows.MehNanos + finish_grace_ms * 1e6)
                finishSet();
        }

        private void showCountIn(int? beat)
        {
            if (beat == countInShown)
                return;

            countInShown = beat;
            if (beat is int b)
            {
                countIn.Text = b.ToString(CultureInfo.InvariantCulture);
                countIn.FadeTo(1).ScaleTo(1.15f).ScaleTo(1, 150, Easing.OutQuint);
            }
            else
            {
                countIn.FadeOut(150);
            }
        }

        /// <summary>Where the last few taps have landed; only re-formatted when it moves.</summary>
        private void showDrift()
        {
            double? mean = recentDrift.MeanMs;
            if (mean == driftShown)
                return;

            driftShown = mean;
            drift.Text = DrillFeedback.DescribeDrift(mean);
            drift.Colour = mean is double m && Math.Abs(m) >= DrillFeedback.ON_TIME_MS ? OffbeatColours.PAPER : OffbeatColours.MUTED;
        }

        private void updateSpeedTest(long now)
        {
            int taps = judge!.Taps.Count;
            double seconds = chart!.TimeLimitNanos is long limit ? Math.Min(now, limit) / 1e9 : now / 1e9;
            double rate = recentRate(now);

            combo.Value = taps.ToString(CultureInfo.InvariantCulture);
            showGhost(Ghost?.At(0, chart.TimeLimitNanos is long cap ? Math.Min(now, cap) : now), taps, 0);
            accuracy.Value = seconds.ToString("0.0", CultureInfo.InvariantCulture) + " s";
            unstableRate.Value = (seconds > 0 ? taps / seconds * 15 : 0).ToString("0", CultureInfo.InvariantCulture);
            tapRate.Value = rate.ToString("0.0", CultureInfo.InvariantCulture);

            if (chart.TimeLimitNanos is long l && now >= l)
                finish(completed: true);
        }

        private void showStats(DrillStats stats, long now)
        {
            combo.Value = stats.Combo.ToString(CultureInfo.InvariantCulture) + "×";
            accuracy.Value = (stats.Accuracy * 100).ToString("0.00", CultureInfo.InvariantCulture) + "%";
            unstableRate.Value = stats.Great + stats.Ok + stats.Meh >= 2 ? stats.UnstableRate.ToString("0", CultureInfo.InvariantCulture) : "–";
            tapRate.Value = recentRate(now).ToString("0.0", CultureInfo.InvariantCulture);
            showGhost(Ghost?.At(set, now), stats.Taps, stats.Accuracy);
        }

        /// <summary>
        /// The race: by taps for a speed test, by accuracy otherwise (the ghost judged up to the same moment, so its misses
        /// show as the notes pass, like the player's).
        /// </summary>
        private void showGhost(DrillStats? ghost, int taps, double accuracy)
        {
            if (ghostStat == null)
                return;

            if (ghost is not DrillStats g)
            {
                ghostStat.Value = "It didn't get this far";
                return;
            }

            if (IsSpeedTest)
            {
                int ahead = taps - g.Taps;
                ghostStat.Value = $"{g.Taps.ToString(CultureInfo.InvariantCulture)} taps · you {ahead.ToString("+0;−0;±0", CultureInfo.InvariantCulture)}";
            }
            else
            {
                double ahead = (accuracy - g.Accuracy) * 100;
                ghostStat.Value = $"{(g.Accuracy * 100).ToString("0.00", CultureInfo.InvariantCulture)}% · you {ahead.ToString("+0.00;−0.00;±0.00", CultureInfo.InvariantCulture)}%";
            }

            ghostStat.Highlighted = IsSpeedTest ? taps > g.Taps : accuracy > g.Accuracy;
        }

        /// <summary>Taps in the last second.</summary>
        private double recentRate(long now)
        {
            var taps = judge!.Taps;
            int count = 0;
            for (int i = taps.Count - 1; i >= 0 && taps[i].TimeNanos > now - 1_000_000_000L; i--)
                count++;
            return count;
        }

        private void finishSet()
        {
            judge!.Finish();
            sets.Add(new DrillSetRun(set, chart!, judge));
            metronome?.Stop();

            if (Spec is BpmLadderDrill ladder && DrillRun.LadderContinues(ladder, set, judge.Stats))
            {
                int next = set + 1;
                playing = false;
                status.Text = $"Next: {ladder.SetBpm(next).ToString("0.#", CultureInfo.InvariantCulture)} BPM";
                Scheduler.AddDelayed(() =>
                {
                    if (Run != null)
                        return;
                    playing = true;
                    startSet(next);
                }, ladder_pause_ms);
                return;
            }

            finish(completed: true);
        }

        private void finish(bool completed)
        {
            if (Run != null)
                return;

            if (!IsSpeedTest && playing && judge != null && chart != null && (sets.Count == 0 || sets[^1].Judge != judge))
            {
                // Stopped mid-chart: keep what was played.
                judge.Finish();
                sets.Add(new DrillSetRun(set, chart, judge));
            }
            else if (IsSpeedTest && judge != null)
            {
                sets.Add(new DrillSetRun(0, chart!, judge));
            }

            playing = false;
            metronome?.Stop();
            metronome?.BeatVolume = 1;
            Run = new DrillRun(Spec, Settings.OverallDifficulty, sets.ToArray(), completed, IsSpeedTest ? 0 : Settings.OffsetNanos);
            Finished?.Invoke(Run);
        }

        private void onMetronomeChanged(Metronome? replacement)
        {
            if (!IsSpeedTest && (playing || sets.Count > 0) && Run == null)
            {
                status.Text = "The audio device changed, so the drill was stopped.";
                Stop();
            }
        }

        protected override void Dispose(bool isDisposing)
        {
            if (playing)
                metronome?.Stop();

            // Null if it never loaded.
            timedInput?.EventReceived -= onInput;
            metronomeHost?.MetronomeChanged -= onMetronomeChanged;

            base.Dispose(isDisposing);
        }
    }
}
