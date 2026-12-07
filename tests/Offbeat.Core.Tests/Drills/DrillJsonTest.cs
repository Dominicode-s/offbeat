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
