using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Offbeat.Core.Scoring;
using Offbeat.Game.Graphics;
using osu.Framework.Allocation;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Graphics.Sprites;
using osu.Framework.Platform;

namespace Offbeat.Game.Offset
{
    /// <summary>
    /// The result of an offset test: the value to set in osu! (per client, signs handled), the statistics behind it, the
    /// hit error distribution, and plain notes when something deserves a caveat.
    /// </summary>
    public partial class OffsetResults : CompositeDrawable
    {
        private static readonly CultureInfo invariant = CultureInfo.InvariantCulture;

        /// <summary>
        /// Wired headphones or speakers typically come out at 20–60 ms in total; wireless audio adds 150–300 ms. Offsets beyond
        /// this get a note.
        /// </summary>
        private const int large_offset_ms = 120;

        private readonly OffsetTestSession session;

        [Resolved(CanBeNull = true)]
        private Clipboard? clipboard { get; set; }

        public OffsetResults(OffsetTestSession session)
        {
            this.session = session ?? throw new ArgumentNullException(nameof(session));
            RelativeSizeAxes = Axes.X;
            AutoSizeAxes = Axes.Y;
        }

        /// <summary>The value recommended for <paramref name="client"/>.</summary>
        public int RecommendedFor(OsuClient client) => OffsetRecommendation.For(client, session.Analysis.Stats.MeanNanos);

        /// <summary>The notes shown under the result (for tests).</summary>
        public IReadOnlyList<string> Notes { get; private set; } = Array.Empty<string>();

        [BackgroundDependencyLoader]
        private void load()
        {
            var analysis = session.Analysis;
            var stats = analysis.Stats;
            bool diagnostic = session.Mode != OffsetTestMode.Audio;
            int stable = RecommendedFor(OsuClient.Stable);
            int lazer = RecommendedFor(OsuClient.Lazer);

            Notes = notes(analysis, diagnostic, stable).ToList();

            var headline = new Stat(diagnostic ? $"{modeName(session.Mode)} latency (a diagnostic)" : "Set your osu! offset to", OffbeatFont.FIGURE)
            {
                Value = diagnostic ? signedMs(stats.MeanNanos) : $"{signed(stable)} ms",
                Highlighted = !diagnostic,
            };

            InternalChild = new FillFlowContainer
            {
                RelativeSizeAxes = Axes.X,
                AutoSizeAxes = Axes.Y,
                Direction = FillDirection.Vertical,
                Spacing = new osuTK.Vector2(0, 32),
                Children = new Drawable[]
                {
                    headline,
                    new FillFlowContainer
                    {
                        AutoSizeAxes = Axes.Both,
                        Direction = FillDirection.Vertical,
                        Spacing = new osuTK.Vector2(0, 12),
                        Alpha = diagnostic ? 0 : 1,
                        Children = new Drawable[]
                        {
                            clientLine("osu! (stable)", "Options › Audio › Universal offset", stable),
                            clientLine("osu!(lazer)", "Settings › Audio › Audio offset", lazer),
                        },
                    },
                    new FillFlowContainer
                    {
                        AutoSizeAxes = Axes.Both,
                        Direction = FillDirection.Horizontal,
                        Spacing = new osuTK.Vector2(48, 0),
                        Children = new Drawable[]
                        {
                            new Stat("Mean error") { Value = $"{signedMs(stats.MeanNanos)} {(stats.MeanNanos >= 0 ? "late" : "early")}" },
                            new Stat("Median") { Value = signedMs(stats.MedianNanos) },
                            new Stat("Unstable rate") { Value = stats.UnstableRate.ToString("0", invariant) },
                            new Stat("Precision") { Value = "±" + (analysis.ConfidenceHalfWidthNanos / 1e6).ToString("0.0", invariant) + " ms" },
                            new Stat("Taps used") { Value = $"{analysis.Used.Count.ToString(invariant)} of {session.Counted.ToString(invariant)}" },
                        },
                    },
                    new HitErrorGraph(new HitErrorHistogram(analysis.Used.Select(u => u.ErrorNanos), HitErrorGraph.BIN_WIDTH_NANOS, HitErrorGraph.BINS))
                    {
                        Width = 0.7f,
                    },
                    new TextFlowContainer(t =>
                    {
                        t.Font = OffbeatFont.Sans(OffbeatFont.BODY);
                        t.Colour = OffbeatColours.MUTED;
                    })
                    {
                        Width = 720,
                        AutoSizeAxes = Axes.Y,
                        Text = string.Join("\n\n", Notes),
                    },
                },
            };
        }

        private static IEnumerable<string> notes(OffsetAnalysis analysis, bool diagnostic, int stable)
        {
            if (diagnostic)
            {
                yield return "This mode measures how late you tap a visual cue, which includes your display's latency. It's a diagnostic: "
                             + "for the offset to set in osu!, run the test in Audio mode.";
            }

            if (!analysis.Settled)
            {
                yield return "Your timing kept drifting during the test, so this result is less certain than usual. "
                             + "Take a moment, then run it again.";
            }

            if (Math.Abs(stable) >= large_offset_ms)
            {
                yield return "That's an unusually large offset. Wireless (Bluetooth) headphones often add this much delay; "
                             + "wired headphones or speakers will give a much smaller one.";
            }

            if (!diagnostic)
            {
                yield return "This is the universal (global) offset for all beatmaps. osu! (stable)'s per-beatmap local offset works the "
                             + "opposite way round; leave those at 0 unless a single map is off.";
                yield return "Offsets change with your audio device: run the test again if you switch headphones or speakers.";
            }
        }

        private FillFlowContainer clientLine(string client, string where, int value) => new FillFlowContainer
        {
            AutoSizeAxes = Axes.Both,
            Direction = FillDirection.Horizontal,
            Spacing = new osuTK.Vector2(24, 0),
            Children = new Drawable[]
            {
                new SpriteText
                {
                    Text = client,
                    Width = 120,
                    Anchor = Anchor.CentreLeft,
                    Origin = Anchor.CentreLeft,
                    Font = OffbeatFont.Sans(OffbeatFont.BODY, FontWeight.Medium),
                    Colour = OffbeatColours.PAPER,
                },
                new SpriteText
                {
                    Text = where,
                    Width = 280,
                    Anchor = Anchor.CentreLeft,
                    Origin = Anchor.CentreLeft,
                    Font = OffbeatFont.Sans(OffbeatFont.BODY),
                    Colour = OffbeatColours.MUTED,
                },
                new SpriteText
                {
                    Text = $"{signed(value)} ms",
                    Width = 80,
                    Anchor = Anchor.CentreLeft,
                    Origin = Anchor.CentreLeft,
                    Font = OffbeatFont.Mono(OffbeatFont.BODY),
                    Colour = OffbeatColours.PAPER,
                },
                new OffbeatButton("Copy", () => clipboard?.SetText(value.ToString(invariant))) { Anchor = Anchor.CentreLeft, Origin = Anchor.CentreLeft },
            },
        };

        private static string modeName(OffsetTestMode mode) => mode == OffsetTestMode.Visual ? "Visual" : "Combined";

        private static string signed(int ms) => ms.ToString("+0;−0;0", invariant);

        private static string signedMs(double nanos) => (nanos / 1e6).ToString("+0.0;−0.0;0.0", invariant) + " ms";
    }
}
