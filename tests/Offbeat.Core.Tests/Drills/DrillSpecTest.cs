using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using NUnit.Framework;
using Offbeat.Core.Drills;

namespace Offbeat.Core.Tests.Drills
{
    [TestFixture]
    public class DrillSpecTest
    {
        private const long ms = 1_000_000;

        /// <summary>One of every type, with the seed doing something wherever the type uses it.</summary>
        public static IEnumerable<DrillSpec> Samples()
        {
            yield return new StreamDrill { Seed = 1, Bpm = 180, Notes = 64 };
            yield return new BurstDrill { Seed = 1, Bpm = 200, BurstSize = 7, SizeVariation = 3, GapQuarters = 3, Bursts = 20 };
            yield return new DeathstreamDrill { Seed = 1, StartBpm = 170, EndBpm = 200, Seconds = 30 };
            yield return new SpeedTestDrill { Seed = 1, Seconds = 10 };
            yield return new SingleTapDrill { Seed = 1, Bpm = 150, Snap = SingleTapSnap.Quarter, Notes = 64 };
            yield return new AlternateCheckDrill { Seed = 1, Bpm = 170, Notes = 64, Strict = false };
            yield return new RhythmDrill { Seed = 1, Bpm = 140, Snaps = RhythmSnaps.Half | RhythmSnaps.Third | RhythmSnaps.Quarter | RhythmSnaps.Sixth | RhythmSnaps.Rest, Beats = 64 };
            yield return new GallopDrill { Seed = 1, Bpm = 190, Pattern = GallopPattern.CutStream, Beats = 32 };
            yield return new BpmLadderDrill { Seed = 1, StartBpm = 150, StepBpm = 10, NotesPerSet = 32, MaxSets = 8 };
            yield return new GallopDrill { Seed = 1, Bpm = 175.5, Pattern = GallopPattern.Triple, Beats = 16 };
            yield return new StreamDrill { Seed = 1, Bpm = 222, Notes = 33, TapStyle = TapStyle.Any };
            yield return new MapSectionDrill { Seed = 1, Title = "Artist - Song [Insane] · 1:02", Bpm = 180, SourceBpm = 200, Ticks = [0, 12, 24, 36, 48, 64, 80, 96], TapStyle = TapStyle.Alternate };
        }

        [TestCaseSource(nameof(Samples))]
        public void TestSameSpecSameChart(DrillSpec spec)
        {
            var a = spec.Generate();
            var b = (spec with { }).Generate();

            Assert.That(b.Notes, Is.EqualTo(a.Notes));
            Assert.That(b.TimeLimitNanos, Is.EqualTo(a.TimeLimitNanos));
            Assert.That(b.TapTarget, Is.EqualTo(a.TapTarget));
        }

        [TestCaseSource(nameof(Samples))]
        public void TestNotesAreIndexedAndInOrder(DrillSpec spec)
        {
            var notes = spec.Generate().Notes;

            for (int i = 0; i < notes.Count; i++)
            {
                Assert.That(notes[i].Index, Is.EqualTo(i));
                if (i > 0)
                    Assert.That(notes[i].TimeNanos, Is.GreaterThan(notes[i - 1].TimeNanos));
            }

            if (notes.Count > 0)
                Assert.That(notes[0].TimeNanos, Is.Zero, "starts on the first note");
        }

        /// <summary>
        /// The charts generated today, pinned. If one of these changes, a generator has changed what it produces for an
        /// existing version: old runs could no longer be re-scored. Make the change a new version instead.
        /// </summary>
        [TestCase(0, "366038a89406e340")]
        [TestCase(1, "50466e2ac75ee453")]
        [TestCase(2, "c8c7fcb3410ceb3b")]
        [TestCase(3, "9af65057f7fe5e2f")]
        [TestCase(4, "9a92ff3d89c44d68")]
        [TestCase(5, "b2365d0c689078e0")]
        [TestCase(6, "568232b2a45a2517")]
        [TestCase(7, "79a83d618bc9cfd3")]
        [TestCase(8, "c93dfce86fe5aa8e")]
        [TestCase(9, "a762428caa0977ad")]
        [TestCase(10, "85ec876bf5ff10be")]
        public void TestChartsArePinned(int sample, string expected)
        {
            var spec = Samples().ElementAt(sample);
            Assert.That(fingerprint(spec.Generate()), Is.EqualTo(expected), spec.Describe());
        }

        [TestCaseSource(nameof(Samples))]
        public void TestSeedOnlyMattersWhereItsUsed(DrillSpec spec)
        {
            bool usesSeed = spec is BurstDrill or RhythmDrill or GallopDrill { Pattern: GallopPattern.CutStream };
            var other = (spec with { Seed = 2 }).Generate();

            if (usesSeed)
                Assert.That(other.Notes, Is.Not.EqualTo(spec.Generate().Notes));
            else
                Assert.That(other.Notes, Is.EqualTo(spec.Generate().Notes));
        }

        [Test]
        public void TestStreamTiming()
        {
            // 180 BPM: a 1/4 note is 83.333... ms; times round to the nearest nanosecond from the start, so error never builds up.
            var notes = new StreamDrill { Bpm = 180, Notes = 301 }.Generate().Notes;

            Assert.That(notes[1].TimeNanos, Is.EqualTo(83_333_333));
            Assert.That(notes[2].TimeNanos, Is.EqualTo(166_666_667));
            Assert.That(notes[3].TimeNanos, Is.EqualTo(250_000_000));
            Assert.That(notes[300].TimeNanos, Is.EqualTo(25_000 * ms));
        }

        [Test]
        public void TestKeysFollowTheStyle()
        {
            Assert.That(keys(new StreamDrill { Notes = 4, TapStyle = TapStyle.Alternate }), Is.EqualTo("PSPS"));
            Assert.That(keys(new StreamDrill { Notes = 4, TapStyle = TapStyle.SingleTap }), Is.EqualTo("PPPP"));
            Assert.That(keys(new StreamDrill { Notes = 4, TapStyle = TapStyle.Any }), Is.EqualTo("AAAA"));
            Assert.That(keys(new AlternateCheckDrill { Notes = 5 }), Is.EqualTo("PSPSP"));
            Assert.That(keys(new SingleTapDrill { Notes = 3 }), Is.EqualTo("PPP"));
            Assert.That(keys(new BurstDrill { BurstSize = 3, Bursts = 2 }), Is.EqualTo("PSPPSP"), "each burst starts on the first key");
        }

        [Test]
        public void TestSingleTapSnaps()
        {
            Assert.That(new SingleTapDrill { Bpm = 150, Snap = SingleTapSnap.Half, Notes = 2 }.Generate().Notes[1].TimeNanos, Is.EqualTo(200 * ms));
            Assert.That(new SingleTapDrill { Bpm = 150, Snap = SingleTapSnap.Quarter, Notes = 2 }.Generate().Notes[1].TimeNanos, Is.EqualTo(100 * ms));
        }

        [Test]
        public void TestBurstShape()
        {
            // 240 BPM: 1/4 = 62.5 ms. Bursts of 3 with 2 quarters' rest: next burst starts 5 quarters on.
            var times = new BurstDrill { Bpm = 240, BurstSize = 3, GapQuarters = 2, Bursts = 2 }.Generate().Notes.Select(n => n.TimeNanos / 100_000).ToArray();
            Assert.That(times, Is.EqualTo(new long[] { 0, 625, 1250, 3125, 3750, 4375 }));
        }

        [Test]
        public void TestSeededChartMatchesIndependentImplementation()
        {
            // Sizes for seed 1 worked out by a separate implementation (Python) of xoshiro256** and Lemire's method:
            // the chart depends only on the published algorithms, not on anything .NET-specific.
            var spec = new BurstDrill { Seed = 1, Bpm = 200, BurstSize = 7, SizeVariation = 3, GapQuarters = 3, Bursts = 20 };
            Assert.That(burstSizes(spec.Generate(), gapNanos: 2 * 75 * ms), Is.EqualTo(new[] { 8, 7, 8, 6, 8, 5, 4, 6, 10, 7, 10, 10, 10, 8, 8, 10, 4, 7, 4, 4 }));
        }

        [Test]
        public void TestBurstSizesVaryWithinBounds()
        {
            var spec = new BurstDrill { Bpm = 180, BurstSize = 7, SizeVariation = 3, GapQuarters = 2, Bursts = 200 };
            var sizes = burstSizes(spec.Generate(), gapNanos: 2 * 83_333_333);

            Assert.That(sizes, Has.Count.EqualTo(200));
            Assert.That(sizes, Has.All.InRange(4, 10));
            Assert.That(sizes.Distinct().Count(), Is.EqualTo(7), "every size turns up");
        }

        [Test]
        public void TestDeathstreamRamps()
        {
            var notes = new DeathstreamDrill { StartBpm = 150, EndBpm = 300, Seconds = 60 }.Generate().Notes;
            double firstGapMs = (notes[1].TimeNanos - notes[0].TimeNanos) / 1e6;
            double lastGapMs = (notes[^1].TimeNanos - notes[^2].TimeNanos) / 1e6;

            Assert.That(firstGapMs, Is.EqualTo(100).Within(0.001), "150 BPM 1/4");
            Assert.That(lastGapMs, Is.EqualTo(50).Within(0.5), "near 300 BPM 1/4 by the end");
            Assert.That(notes[^1].TimeNanos, Is.LessThanOrEqualTo(60_000 * ms));
            Assert.That(notes[^1].TimeNanos, Is.GreaterThan(60_000 * ms - 51 * ms));

            // Average tempo 225 BPM over 60 s is about 900 quarter notes.
            Assert.That(notes, Has.Count.InRange(890, 910));
        }

        [Test]
        public void TestSteadyDeathstreamIsAStream()
        {
            var deathstream = new DeathstreamDrill { StartBpm = 200, EndBpm = 200, Seconds = 10 }.Generate().Notes;
            var gaps = deathstream.Zip(deathstream.Skip(1), (a, b) => b.TimeNanos - a.TimeNanos).Distinct().ToArray();
            Assert.That(gaps, Is.EqualTo(new long[] { 75 * ms }));
            Assert.That(deathstream, Has.Count.EqualTo(134), "0 to 9.975 s inclusive at 75 ms");
        }

        [Test]
        public void TestSpeedTest()
        {
            var timed = new SpeedTestDrill { Seconds = 10 }.Generate();
            Assert.That(timed.Notes, Is.Empty);
            Assert.That(timed.TimeLimitNanos, Is.EqualTo(10_000 * ms));
            Assert.That(timed.TapTarget, Is.Null);

            var counted = new SpeedTestDrill { Taps = 100 }.Generate();
            Assert.That(counted.TapTarget, Is.EqualTo(100));
            Assert.That(counted.TimeLimitNanos, Is.Null);
            Assert.That(counted.DurationNanos, Is.Zero);
        }

        [Test]
        public void TestRhythmUsesOnlyChosenSnaps()
        {
            // At 120 BPM a beat is 500 ms; 1/3 and 1/6 are 166.67 and 83.33 ms.
            var notes = new RhythmDrill { Bpm = 120, Snaps = RhythmSnaps.Third | RhythmSnaps.Sixth, Beats = 256, Seed = 5 }.Generate().Notes;
            var gaps = notes.Zip(notes.Skip(1), (a, b) => b.TimeNanos - a.TimeNanos).Distinct().Order().ToArray();

            Assert.That(gaps, Is.SubsetOf(new long[] { 83_333_333, 83_333_334, 166_666_666, 166_666_667, 166_666_666 + 1 }));
            Assert.That(gaps, Has.Some.LessThan(100 * ms).And.Some.GreaterThan(100 * ms), "both used");
        }

        [Test]
        public void TestRhythmRests()
        {
            var spec = new RhythmDrill { Bpm = 120, Snaps = RhythmSnaps.Half | RhythmSnaps.Rest, Beats = 512, Seed = 11 };
            var notes = spec.Generate().Notes;
            var gaps = notes.Zip(notes.Skip(1), (a, b) => b.TimeNanos - a.TimeNanos).ToArray();

            Assert.That(notes[0].TimeNanos, Is.Zero, "first beat isn't a rest");
            Assert.That(gaps.Distinct().Order(), Is.EqualTo(new long[] { 250 * ms, 750 * ms }), "1/2s, and single rests (never two in a row)");
            Assert.That(notes[^1].TimeNanos, Is.EqualTo(512 * 500 * ms), "ends on the downbeat after the last beat");
        }

        [Test]
        public void TestGallopPatterns()
        {
            Assert.That(new GallopDrill { Bpm = 120, Pattern = GallopPattern.Gallop, Beats = 4 }.Generate().Notes.Select(n => n.TimeNanos / ms),
                Is.EqualTo(new long[] { 0, 125, 500, 625, 1000, 1125, 1500, 1625, 2000 }));
            Assert.That(new GallopDrill { Bpm = 120, Pattern = GallopPattern.Triple, Beats = 4 }.Generate().Notes.Select(n => n.TimeNanos / ms).Take(7),
                Is.EqualTo(new long[] { 0, 125, 250, 500, 625, 750, 1000 }));
        }

        [Test]
        public void TestCutStreamRuns()
        {
            var notes = new GallopDrill { Bpm = 120, Pattern = GallopPattern.CutStream, Beats = 256, Seed = 3 }.Generate();
            var runs = burstSizes(notes, gapNanos: 2 * 125 * ms);

            // The last run can be cut short by the end.
            Assert.That(runs.Take(runs.Count - 1), Has.All.InRange(3, 7));
            Assert.That(runs.Distinct().Count(), Is.GreaterThanOrEqualTo(5));
        }

        [Test]
        public void TestLadderSets()
        {
            var ladder = new BpmLadderDrill { StartBpm = 150, StepBpm = 10, NotesPerSet = 16, MaxSets = 5 };

            Assert.That(ladder.SetBpm(4), Is.EqualTo(190));
            Assert.That(ladder.GenerateSet(2).Notes[1].TimeNanos, Is.EqualTo(new StreamDrill { Bpm = 170, Notes = 2 }.Generate().Notes[1].TimeNanos));
            Assert.That(ladder.GenerateSet(2).Spec, Is.SameAs(ladder));
            Assert.That(ladder.Generate().Notes, Is.EqualTo(ladder.GenerateSet(0).Notes));
            Assert.Throws<ArgumentOutOfRangeException>(() => ladder.GenerateSet(5));
        }

        public static IEnumerable<TestCaseData> Invalid()
        {
            yield return new TestCaseData(new StreamDrill { Bpm = 59 }, "Bpm");
            yield return new TestCaseData(new StreamDrill { Bpm = double.NaN }, "Bpm");
            yield return new TestCaseData(new StreamDrill { Notes = 5000 }, "Notes");
            yield return new TestCaseData(new StreamDrill { TapStyle = (TapStyle)9 }, "TapStyle");
            yield return new TestCaseData(new StreamDrill { Version = 2 }, "Version");
            yield return new TestCaseData(new StreamDrill { Version = 0 }, "Version");
            yield return new TestCaseData(new BurstDrill { BurstSize = 2 }, "BurstSize");
            yield return new TestCaseData(new BurstDrill { BurstSize = 5, SizeVariation = 4 }, "SizeVariation");
            yield return new TestCaseData(new BurstDrill { BurstSize = 15, Bursts = 512 }, "Bursts");
            yield return new TestCaseData(new DeathstreamDrill { StartBpm = 400, EndBpm = 400, Seconds = 600 }, "Seconds");
            yield return new TestCaseData(new SpeedTestDrill { Seconds = 10, Taps = 100 }, "Seconds");
            yield return new TestCaseData(new SpeedTestDrill(), "Seconds");
            yield return new TestCaseData(new DeathstreamDrill { StartBpm = 256, EndBpm = 256, Seconds = 240 }, "Seconds"); // 4097 notes
            yield return new TestCaseData(new RhythmDrill { Snaps = RhythmSnaps.Quarter, Beats = 1024 }, "Beats"); // 4097 notes
            yield return new TestCaseData(new SpeedTestDrill { Seconds = 0 }, "Seconds");
            yield return new TestCaseData(new RhythmDrill { Snaps = RhythmSnaps.Rest }, "Snaps");
            yield return new TestCaseData(new RhythmDrill { Snaps = (RhythmSnaps)64 }, "Snaps");
            yield return new TestCaseData(new RhythmDrill { Bpm = 301 }, "Bpm");
            yield return new TestCaseData(new GallopDrill { Pattern = (GallopPattern)7 }, "Pattern");
            yield return new TestCaseData(new BpmLadderDrill { StartBpm = 300, StepBpm = 20, MaxSets = 10 }, "MaxSets");
            yield return new TestCaseData(new BpmLadderDrill { StepBpm = 0.5 }, "StepBpm");
        }

        [TestCaseSource(nameof(Invalid))]
        public void TestInvalidSpecsAreRefused(DrillSpec spec, string parameter)
        {
            var e = Assert.Throws<ArgumentException>(() => spec.Generate())!;
            Assert.That(e.ParamName, Is.EqualTo(parameter));
        }

        [Test]
        public void TestLargestChartsFit()
        {
            Assert.That(new RhythmDrill { Snaps = RhythmSnaps.Quarter, Beats = 1023 }.Generate().Notes, Has.Count.EqualTo(4093));
            Assert.That(new DeathstreamDrill { StartBpm = 255, EndBpm = 255, Seconds = 240 }.Generate().Notes, Has.Count.EqualTo(4081));
            Assert.That(new StreamDrill { Notes = DrillSpec.MAX_NOTES }.Generate().Notes, Has.Count.EqualTo(DrillSpec.MAX_NOTES));
        }

        [Test]
        public void TestDescriptions()
        {
            Assert.That(new StreamDrill { Bpm = 200, Notes = 256 }.Describe(), Is.EqualTo("Stream · 200 BPM · 256 notes · alternate"));
            Assert.That(new BurstDrill { Bpm = 180, Bursts = 32, BurstSize = 5, SizeVariation = 2, TapStyle = TapStyle.Any }.Describe(),
                Is.EqualTo("Burst · 180 BPM · 32 × 5±2"));
            Assert.That(new DeathstreamDrill { StartBpm = 170, EndBpm = 190.5, Seconds = 60 }.Describe(), Is.EqualTo("Deathstream · 170→190.5 BPM · 60 s · alternate"));
            Assert.That(new SpeedTestDrill { Taps = 100 }.Describe(), Is.EqualTo("Speed test · 100 taps"));
            Assert.That(new RhythmDrill { Bpm = 150, Beats = 64, Snaps = RhythmSnaps.Third | RhythmSnaps.Rest }.Describe(), Is.EqualTo("Rhythm · 150 BPM · 64 beats · 1/3, rests"));
            Assert.That(new GallopDrill { Pattern = GallopPattern.CutStream, Bpm = 180, Beats = 64 }.Describe(), Is.EqualTo("Cut stream · 180 BPM · 64 beats"));
        }

        private static string keys(DrillSpec spec) =>
            string.Concat(spec.Generate().Notes.Select(n => n.Key switch { KeyRole.Primary => 'P', KeyRole.Secondary => 'S', _ => 'A' }));

        /// <summary>Lengths of the runs of notes separated by gaps of at least <paramref name="gapNanos"/>.</summary>
        private static List<int> burstSizes(DrillChart chart, long gapNanos)
        {
            var sizes = new List<int>();
            int run = 1;

            for (int i = 1; i < chart.Notes.Count; i++)
            {
                if (chart.Notes[i].TimeNanos - chart.Notes[i - 1].TimeNanos >= gapNanos - 2)
                {
                    sizes.Add(run);
                    run = 0;
                }

                run++;
            }

            sizes.Add(run);
            return sizes;
        }

        /// <summary>A hash of everything a chart says, for pinning.</summary>
        private static string fingerprint(DrillChart chart)
        {
            var text = new StringBuilder();
            foreach (var n in chart.Notes)
                text.Append(System.Globalization.CultureInfo.InvariantCulture, $"{n.Index},{n.TimeNanos},{(int)n.Key};");
            text.Append(System.Globalization.CultureInfo.InvariantCulture, $"limit={chart.TimeLimitNanos};taps={chart.TapTarget}");
            return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())))[..16];
        }
    }
}
