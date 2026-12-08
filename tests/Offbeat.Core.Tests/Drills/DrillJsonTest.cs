using System;
using System.Linq;
using System.Text.Json.Nodes;
using NUnit.Framework;
using Offbeat.Core.Drills;

namespace Offbeat.Core.Tests.Drills
{
    [TestFixture]
    public class DrillJsonTest
    {
        [TestCaseSource(typeof(DrillSpecTest), nameof(DrillSpecTest.Samples))]
        public void TestRoundTrip(DrillSpec spec)
        {
            var read = DrillJson.Deserialize(DrillJson.Serialize(spec));

            Assert.That(read, Is.EqualTo(spec));
            Assert.That(read.Generate().Notes, Is.EqualTo(spec.Generate().Notes));
        }

        [Test]
        public void TestFormat()
        {
            string json = DrillJson.Serialize(new StreamDrill { Seed = 12345678901234567890UL, Bpm = 200, Notes = 256, TapStyle = TapStyle.SingleTap });

            Assert.That(json, Is.EqualTo("""{"kind":"stream","bpm":200,"notes":256,"tapStyle":"SingleTap","version":1,"seed":12345678901234567890}"""));
        }

        [Test]
        public void TestFlagsAndNullsReadBack()
        {
            var spec = (RhythmDrill)DrillJson.Deserialize("""{"kind":"rhythm","seed":3,"version":1,"bpm":150,"snaps":"Half, Sixth, Rest","beats":32}""");
            Assert.That(spec.Snaps, Is.EqualTo(RhythmSnaps.Half | RhythmSnaps.Sixth | RhythmSnaps.Rest));

            var speed = (SpeedTestDrill)DrillJson.Deserialize("""{"kind":"speed-test","version":1,"seed":0,"seconds":null,"taps":50}""");
            Assert.That(speed.Taps, Is.EqualTo(50));
        }

        [TestCaseSource(typeof(DrillSpecTest), nameof(DrillSpecTest.Samples))]
        public void TestEveryFieldIsRequired(DrillSpec spec)
        {
            var full = JsonNode.Parse(DrillJson.Serialize(spec))!.AsObject();

            foreach (string field in full.Select(p => p.Key).Where(k => k != "kind").ToArray())
            {
                var partial = full.DeepClone().AsObject();
                partial.Remove(field);
                Assert.Throws<FormatException>(() => DrillJson.Deserialize(partial.ToJsonString()), $"without {field}");
            }
        }

        [Test]
        public void TestDeathstreamJustOverTheCapIsRefusedNotCrashed()
        {
            // 255.99999999375 BPM: the rounded 1/4 gap is a hair shorter than the exact one, so one more note fits.
            const string json = """{"kind":"deathstream","version":1,"seed":0,"startBpm":255.99999999375,"endBpm":255.99999999375,"seconds":240,"tapStyle":"Any"}""";
            Assert.Throws<FormatException>(() => DrillJson.Deserialize(json));
        }

        [Test]
        public void TestAnyValidDeathstreamGenerates()
        {
            // Near the cap, where rounding decides: anything that passes validation must generate.
            var random = new DrillRandom(2026);
            for (int i = 0; i < 20_000; i++)
            {
                int seconds = random.NextInt(5, 600);
                double bpm = 4096.0 * 15 / seconds * (0.98 + random.NextInt(40_000) / 1e6);
                if (bpm is < DrillSpec.MIN_BPM or > DrillSpec.MAX_BPM)
                    continue;

                var spec = new DeathstreamDrill { StartBpm = bpm, EndBpm = random.NextInt(2) == 0 ? bpm : DrillSpec.MIN_BPM, Seconds = seconds };
                bool valid = true;
                try
                {
                    spec.Validate();
                }
                catch (ArgumentException)
                {
                    valid = false;
                }

                if (valid)
                    Assert.DoesNotThrow(() => spec.Generate(), $"{seconds} s at {bpm} BPM");
            }
        }

        [TestCase(154, 398.961037987013)]
        [TestCase(157, 391.33757866242036)]
        [TestCase(240, 255.99999999375)]
        [TestCase(240, 255)]
        [TestCase(600, 102.4)]
        public void TestValidDeathstreamsAlwaysGenerate(int seconds, double bpm)
        {
            var spec = new DeathstreamDrill { StartBpm = bpm, EndBpm = bpm, Seconds = seconds };

            try
            {
                spec.Validate();
            }
            catch (ArgumentException)
            {
                return; // refused up front: fine
            }

            Assert.That(spec.Generate().Notes, Has.Count.LessThanOrEqualTo(DrillSpec.MAX_NOTES));
        }

        [TestCase("""{"kind":"stream","version":1,"seed":0,"bpm":1000,"notes":64,"tapStyle":"Any"}""", "Bpm")]
        [TestCase("""{"kind":"stream","bpm":180}""", "version")]
        [TestCase("""{"kind":"stream","version":2,"seed":0,"bpm":180,"notes":64,"tapStyle":"Any"}""", "version 2")]
        [TestCase("""{"kind":"teleport"}""", "")]
        [TestCase("""{"bpm":180}""", "")]
        [TestCase("""{"kind":"stream","bmp":180}""", "bmp")]
        [TestCase("""{"kind":"stream","tapStyle":"Sideways"}""", "")]
        [TestCase("""not json""", "")]
        [TestCase("""null""", "")]
        public void TestRejectsInvalid(string json, string mentions)
        {
            var e = Assert.Throws<FormatException>(() => DrillJson.Deserialize(json))!;
            Assert.That(e.Message, Does.Contain(mentions).IgnoreCase);
        }
    }
}
