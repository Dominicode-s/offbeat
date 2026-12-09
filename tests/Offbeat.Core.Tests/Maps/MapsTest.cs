using System;
using System.Linq;
using NUnit.Framework;
using Offbeat.Core.Drills;
using Offbeat.Core.Maps;

namespace Offbeat.Core.Tests.Maps
{
    [TestFixture]
    public class MapsTest
    {
        /// <summary>
        /// 200 BPM (300 ms a beat) from 1000 ms, 150 BPM from 10000 ms. A 16-note 1/4 stream at 2200 ms, a 5-note burst at
        /// 6000 ms, a spinner, then a 12-note stream at 150 BPM with one note 2 ms off the grid.
        /// </summary>
        private static string sample()
        {
            var lines = new System.Collections.Generic.List<string>
            {
                "﻿osu file format v14",
                "",
                "[General]",
                "AudioFilename: audio.mp3",
                "Mode: 0",
                "",
                "[Metadata]",
                "Title:Song",
                "Artist:Artist",
                "Creator:mapper",
                "Version:Insane",
                "",
                "[TimingPoints]",
                "1000,300,4,2,0,60,1,0",
                "5000,-50,4,2,0,60,0,0",
                "10000,400,4,2,0,60,1,0",
                "",
                "[HitObjects]",
            };

            for (int i = 0; i < 16; i++)
                lines.Add($"256,192,{2200 + i * 75},{(i == 0 ? 5 : 1)},0,0:0:0:0:");
            for (int i = 0; i < 5; i++)
                lines.Add($"100,100,{6000 + i * 75},1,0,0:0:0:0:");
            lines.Add("256,192,8000,12,0,9000,0:0:0:0:");
            for (int i = 0; i < 12; i++)
                lines.Add($"256,192,{11200 + i * 100 + (i == 5 ? 2 : 0)},2,0,B|300:200,1,100");

            return string.Join("\r\n", lines);
        }

        [Test]
        public void TestParse()
        {
            var map = OsuBeatmap.Parse(sample());
            Assert.That(map.Name, Is.EqualTo("Artist - Song [Insane]"));
            Assert.That(map.TimingPoints.Select(t => t.Bpm), Is.EqualTo(new[] { 200.0, 150.0 }), "inherited points skipped");
            Assert.That(map.TapTimesMs, Has.Count.EqualTo(16 + 5 + 12), "the spinner left out");
            Assert.That(map.TimingAt(500).Bpm, Is.EqualTo(200), "before the first point: the first");
            Assert.That(map.TimingAt(10500).Bpm, Is.EqualTo(150));
        }

        [TestCase("not a beatmap", "isn't an osu! beatmap")]
        [TestCase("osu file format v14\n[General]\nMode: 3\n[TimingPoints]\n0,300,4,2,0,60,1,0\n[HitObjects]\n64,192,1000,1,0", "Only osu!standard")]
        [TestCase("osu file format v14\n[HitObjects]\n64,192,1000,1,0", "no timing")]
        [TestCase("osu file format v14\n[TimingPoints]\n0,300,4,2,0,60,1,0", "no notes")]
        public void TestRefuses(string text, string why) =>
            Assert.That(Assert.Throws<FormatException>(() => OsuBeatmap.Parse(text))!.Message, Does.Contain(why));

        [Test]
        public void TestOldFormatTimingPoints()
        {
            var map = OsuBeatmap.Parse("osu file format v5\n[TimingPoints]\n0,300\n1000,-100\n[HitObjects]\n64,192,1000,1,0");
            Assert.That(map.TimingPoints, Has.Count.EqualTo(1), "a positive beat length is a tempo; a negative one isn't");
        }

        [Test]
        public void TestFindsStreams()
        {
            var sections = StreamSections.Find(OsuBeatmap.Parse(sample()));

            Assert.That(sections, Has.Count.EqualTo(2), "the 5-note burst is too short");
            Assert.That(sections[0].StartMs, Is.EqualTo(2200));
            Assert.That(sections[0].Bpm, Is.EqualTo(200));
            Assert.That(sections[0].Ticks, Is.EqualTo(Enumerable.Range(0, 16).Select(i => i * DrillSpec.QUARTER)));
            Assert.That(sections[0].Describe(), Is.EqualTo("0:02 · 16 notes · 200 BPM"));

            Assert.That(sections[1].Bpm, Is.EqualTo(150));
            Assert.That(sections[1].Ticks, Is.EqualTo(Enumerable.Range(0, 12).Select(i => i * DrillSpec.QUARTER)), "2 ms off snaps back to the grid");
            Assert.That(StreamSections.Hardest(sections), Is.SameAs(sections[0]), "longer and faster");
        }

        [Test]
        public void TestSectionAsADrill()
        {
            var section = StreamSections.Find(OsuBeatmap.Parse(sample()))[0];
            var drill = section.ToDrill("Artist - Song [Insane] · 0:02", bpm: 180);

            Assert.DoesNotThrow(drill.Validate);
            Assert.That(drill.Describe(), Is.EqualTo("Map · Artist - Song [Insane] · 0:02 · 180 BPM (90%) · 16 notes"));

            var chart = drill.Generate();
            Assert.That(chart.Notes, Has.Count.EqualTo(16));
            Assert.That(chart.Notes[1].TimeNanos, Is.EqualTo(83_333_333), "a 1/4 at 180 BPM");

            Assert.That(drill with { }, Is.EqualTo(drill), "the same notes are the same drill");
            Assert.That(drill with { Ticks = [.. drill.Ticks] }, Is.EqualTo(drill), "even in another array");
            Assert.That(DrillJson.Deserialize(DrillJson.Serialize(drill)), Is.EqualTo(drill));
        }

        [Test]
        public void TestNullNotesAreRefused() =>
            Assert.Throws<FormatException>(() => DrillJson.Deserialize(
                """{"kind":"map-section","version":1,"seed":0,"title":"x","bpm":180,"sourceBpm":180,"ticks":null,"tapStyle":"Any"}"""));

        [Test]
        public void TestARedLineAtTheSameTempoDoesNotSplitAStream()
        {
            string text = "osu file format v14\n[TimingPoints]\n0,300,4,2,0,60,1,0\n2600,300,4,2,0,60,1,0\n[HitObjects]\n"
                          + string.Join("\n", Enumerable.Range(0, 16).Select(i => $"256,192,{2000 + i * 75},1,0"));
            Assert.That(StreamSections.Find(OsuBeatmap.Parse(text)).Single().Notes, Is.EqualTo(16));
        }

        [Test]
        public void TestAnOffBeatStartKeepsItsPlaceInTheBeat()
        {
            // Beats every 300 ms from 0; the stream starts a 1/4 after the beat at 2100.
            string text = "osu file format v14\n[TimingPoints]\n0,300,4,2,0,60,1,0\n[HitObjects]\n"
                          + string.Join("\n", Enumerable.Range(0, 12).Select(i => $"256,192,{2175 + i * 75},1,0"));
            var ticks = StreamSections.Find(OsuBeatmap.Parse(text)).Single().Ticks;
            Assert.That(ticks[0], Is.EqualTo(DrillSpec.QUARTER));
            Assert.That(ticks[1], Is.EqualTo(2 * DrillSpec.QUARTER));
        }

        [Test]
        public void TestASlowRedLineIsDoubled()
        {
            // Timed at 42.5 BPM with 1/8 notes: the same rhythm as 1/4 notes at 85 BPM.
            double beat = 60_000 / 42.5;
            string text = $"osu file format v14\n[TimingPoints]\n0,{beat.ToString(System.Globalization.CultureInfo.InvariantCulture)},4,2,0,60,1,0\n[HitObjects]\n"
                          + string.Join("\n", Enumerable.Range(0, 12).Select(i => $"256,192,{Math.Round(i * beat / 8)},1,0"));
            var section = StreamSections.Find(OsuBeatmap.Parse(text)).Single();
            Assert.That(section.Bpm, Is.EqualTo(85).Within(1e-9));
            Assert.That(section.Ticks[1], Is.EqualTo(DrillSpec.QUARTER));
            Assert.DoesNotThrow(() => section.ToDrill("slow").Validate());
        }

        [Test]
        public void TestNothingChosenYet() =>
            Assert.That(Assert.Throws<ArgumentException>(() => new MapSectionDrill().Validate())!.Message, Does.StartWith("Choose a map"));

        [TestCase(new[] { 48, 60 }, "first beat")]
        [TestCase(new[] { -1, 12 }, "first beat")]
        [TestCase(new[] { 0, 12, 12 }, "in order")]
        [TestCase(new[] { 0 }, "between 2")]
        public void TestBadNotes(int[] ticks, string why) =>
            Assert.That(Assert.Throws<ArgumentException>(() => new MapSectionDrill { Title = "x", Ticks = ticks }.Validate())!.Message, Does.Contain(why));
    }
}
