using System;
using System.Linq;
using NUnit.Framework;
using Offbeat.Core.Scoring;
using Offbeat.Game.Graphics;
using Offbeat.Game.Offset;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Graphics.Shapes;

namespace Offbeat.Game.Tests.Visual
{
    [TestFixture]
    public partial class TestSceneOffsetResults : OffbeatTestScene
    {
        private OffsetResults results = null!;

        /// <summary>A finished session for a player who taps <paramref name="meanMs"/> late with the given spread.</summary>
        private static OffsetTestSession play(OffsetTestMode mode, double meanMs, double sdMs, Func<int, double>? drift = null, double bpm = 120)
        {
            var session = new OffsetTestSession(mode, bpm);
            long interval = (long)(60e9 / bpm);
            var random = new Random(7);

            for (int beat = 0; !session.IsComplete && beat < 500; beat++)
            {
                long beatTime = 2_000_000_000L + beat * interval;
                double z = Math.Sqrt(-2 * Math.Log(1 - random.NextDouble())) * Math.Sin(2 * Math.PI * random.NextDouble());
                double errorMs = meanMs + (drift?.Invoke(beat) ?? 0) + z * sdMs;
                session.Add(beatTime + (long)(errorMs * 1e6), beat, beatTime);
            }

            return session;
        }

        private void show(OffsetTestSession session) => AddStep("show results", () => Child = new Container
        {
            RelativeSizeAxes = Axes.Both,
            Children = new Drawable[]
            {
                new Box { RelativeSizeAxes = Axes.Both, Colour = OffbeatColours.INK },
                new Container
                {
                    RelativeSizeAxes = Axes.Both,
                    Padding = new MarginPadding(48),
                    Child = results = new OffsetResults(session),
                },
            },
        });

        [Test]
        public void TestLatePlayer()
        {
            show(play(OffsetTestMode.Audio, meanMs: 23, sdMs: 9));
            AddAssert("stable: negative universal offset, with osu!'s 15 ms correction", () => results.RecommendedFor(OsuClient.Stable) is <= -36 and >= -40);
            AddAssert("lazer: the same", () => results.RecommendedFor(OsuClient.Lazer) == results.RecommendedFor(OsuClient.Stable));
            AddAssert("explains local offset", () => results.Notes.Any(n => n.Contains("local offset")));
            AddAssert("not flagged unsettled", () => !results.Notes.Any(n => n.Contains("drifting")));
            AddAssert("no wireless note", () => !results.Notes.Any(n => n.Contains("Bluetooth")));
        }

        [Test]
        public void TestEarlyPlayer()
        {
            show(play(OffsetTestMode.Audio, meanMs: -35, sdMs: 12));
            AddAssert("positive offset", () => results.RecommendedFor(OsuClient.Stable) > 0);
        }

        [Test]
        public void TestVisualModeIsADiagnostic()
        {
            show(play(OffsetTestMode.Visual, meanMs: 40, sdMs: 15));
            AddAssert("says so", () => results.Notes.Any(n => n.Contains("diagnostic")));
            AddAssert("no local offset advice", () => !results.Notes.Any(n => n.Contains("local offset")));
        }

        [Test]
        public void TestUnsettledPlayerIsWarned()
        {
            // Drifts steadily from +30 to -30 ms over the whole test: never settles, stops at the cap.
            show(play(OffsetTestMode.Audio, meanMs: 0, sdMs: 4, drift: beat => 30 - beat * 0.45));
            AddAssert("warned", () => results.Notes.Any(n => n.Contains("drifting")));
        }

        [Test]
        public void TestHugeOffsetIsQuestioned()
        {
            // 240 ms late at 120 BPM: nearly half a beat, so it could be a whole beat off. Not recommended.
            show(play(OffsetTestMode.Audio, meanMs: 240, sdMs: 10));
            AddAssert("not reliable", () => !results.IsReliable);
            AddAssert("explains", () => results.Notes.Any(n => n.Contains("Bluetooth")));
            AddAssert("suggests 60 BPM", () => results.Notes.Any(n => n.Contains("at 60 BPM")));
        }

        [Test]
        public void TestWirelessDelayAtTheSlowestTempo()
        {
            show(play(OffsetTestMode.Audio, meanMs: 240, sdMs: 10, bpm: 60));
            AddAssert("reliable", () => results.IsReliable);
        }

        [Test]
        public void TestTooLargeEvenAtTheSlowestTempo()
        {
            show(play(OffsetTestMode.Audio, meanMs: 295, sdMs: 10, bpm: 60));
            AddAssert("not reliable", () => !results.IsReliable);
            AddAssert("doesn't suggest the tempo it was already at", () => !results.Notes.Any(n => n.Contains("at 60 BPM")));
            AddAssert("explains", () => results.Notes.Any(n => n.Contains("osu!'s offset can make up for")));
        }

        [Test]
        public void TestLargeButReliableOffsetIsQuestioned()
        {
            show(play(OffsetTestMode.Audio, meanMs: 130, sdMs: 10));
            AddAssert("reliable", () => results.IsReliable);
            AddAssert("mentions wireless headphones", () => results.Notes.Any(n => n.Contains("unusually large")));
        }

        [Test]
        public void TestGraphFitsTheTaps()
        {
            // +60 ms: outside a fixed ±50 ms graph. The range must grow so the taps are drawn, not dropped.
            show(play(OffsetTestMode.Audio, meanMs: 60, sdMs: 8));
            AddAssert("range covers them", () => results.Graph.HalfRangeNanos >= 80_000_000);
            AddAssert("nothing off the edges", () => results.Graph.Histogram.LateOverflow + results.Graph.Histogram.EarlyOverflow == 0);
        }
    }
}
