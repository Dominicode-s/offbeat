using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using NUnit.Framework;
using Offbeat.Core.Drills;
using Offbeat.Core.Training;

namespace Offbeat.Core.Tests.Training
{
    [TestFixture]
    public class PlanShareTest
    {
        [Test]
        public void TestRoundTripsEveryStarterPlan()
        {
            foreach (var plan in StarterPlans.ALL)
            {
                string code = PlanShare.Encode(plan);
                Assert.That(code, Does.StartWith(PlanShare.PREFIX));
                Assert.That(code.Skip(PlanShare.PREFIX.Length).All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'), Is.True, "safe to paste anywhere");
                Assert.That(PlanShare.Decode(code), Is.EqualTo(PlanShare.WithoutSeeds(plan)));
            }
        }

        [Test]
        public void TestTheLargestValidPlanCanBeSharedAndPublished()
        {
            // The most drills a plan can have, each as wordy as a drill gets, with full-precision targets.
            var item = new PlanItem(new BpmLadderDrill { StartBpm = 123.456789, StepBpm = 7.654321, MaxUnstableRate = 149.987654 }, 20,
                new PlanTarget(123.456789012, 0.912345678901));
            var plan = new TrainingPlan(new string('n', 60), new string('d', 500),
                Enumerable.Range(0, TrainingPlan.MAX_TOTAL_ITEMS / TrainingPlan.MAX_ITEMS)
                          .Select(i => new PlanSession(new string('s', 60), Enumerable.Repeat(item, TrainingPlan.MAX_ITEMS).ToArray())).ToArray());
            Assert.DoesNotThrow(plan.Validate);

            int json = Encoding.UTF8.GetByteCount(PlanJson.Serialize(plan));
            Assert.That(json, Is.LessThan(256 * 1024), "well under the server's 512 KB limit");
            Assert.That(json, Is.LessThan(PlanShare.MAX_JSON_BYTES / 2));
            Assert.That(PlanShare.Decode(PlanShare.Encode(plan)), Is.EqualTo(plan));

            var tooBig = plan with { Sessions = plan.Sessions.Append(new PlanSession("One more", new[] { item })).ToArray() };
            Assert.That(Assert.Throws<ArgumentException>(tooBig.Validate)!.Message, Does.Contain("600 drills in all"));
        }

        [Test]
        public void TestSeedsArentShared()
        {
            var plan = new TrainingPlan("P", "", new[] { new PlanSession("A", new[] { new PlanItem(new StreamDrill { Seed = 1234 }, 1, null) }) });
            Assert.That(PlanShare.Decode(PlanShare.Encode(plan)).Sessions[0].Items[0].Drill.Seed, Is.Zero);
        }

        [Test]
        public void TestWhitespaceFromPastingIsIgnored()
        {
            string code = PlanShare.Encode(StarterPlans.ALL[0]);
            string mangled = "  " + code[..20] + "\r\n" + code[20..40] + " " + code[40..] + "\n";
            Assert.That(PlanShare.Decode(mangled), Is.EqualTo(PlanShare.WithoutSeeds(StarterPlans.ALL[0])));
        }

        [Test]
        public void TestBadCodesAreExplained()
        {
            string code = PlanShare.Encode(StarterPlans.ALL[0]);

            Assert.That(Assert.Throws<FormatException>(() => PlanShare.Decode("hello"))!.Message, Does.Contain("isn't a plan share code"));
            Assert.That(Assert.Throws<FormatException>(() => PlanShare.Decode(code[..(code.Length / 2)]))!.Message, Does.Contain("damaged"));
            Assert.That(Assert.Throws<FormatException>(() => PlanShare.Decode(PlanShare.PREFIX + "!!!"))!.Message, Does.Contain("damaged"));
            Assert.Throws<FormatException>(() => PlanShare.Decode(PlanShare.PREFIX + new string('A', PlanShare.MAX_CODE_LENGTH)));
        }

        [Test]
        public void TestInvalidPlansInsideAreRefused()
        {
            Assert.Throws<FormatException>(() => PlanShare.Decode(pack("{\"version\":1,\"name\":\"\",\"description\":\"\",\"sessions\":[]}")));
            Assert.Throws<FormatException>(() => PlanShare.Decode(pack("not json")));
        }

        [Test]
        public void TestHugeContentsAreRefused()
        {
            // Compresses to almost nothing, unpacks past the limit.
            var ex = Assert.Throws<FormatException>(() => PlanShare.Decode(pack(new string(' ', PlanShare.MAX_JSON_BYTES + 10))));
            Assert.That(ex!.Message, Does.Contain("too much"));
        }

        [TestCase("ABCD2345", true, "ABCD2345")]
        [TestCase(" abcd-2345 ", true, "ABCD2345")]
        [TestCase("ABCD234O", false, null)] // O isn't used
        [TestCase("ABCD234", false, null)]
        [TestCase("offbeat-plan:xyz", false, null)]
        public void TestPublishedCodes(string text, bool valid, string? normalised)
        {
            Assert.That(PlanShare.IsPublishedCode(text, out string code), Is.EqualTo(valid));
            if (valid)
                Assert.That(code, Is.EqualTo(normalised));
        }

        [Test]
        public void TestNewPublishedCodesAreValid()
        {
            for (int i = 0; i < 100; i++)
                Assert.That(PlanShare.IsPublishedCode(PlanShare.NewPublishedCode(), out _), Is.True);
        }

        private static string pack(string json)
        {
            using var packed = new MemoryStream();
            using (var deflate = new DeflateStream(packed, CompressionLevel.Optimal, leaveOpen: true))
                deflate.Write(Encoding.UTF8.GetBytes(json));
            return PlanShare.PREFIX + Convert.ToBase64String(packed.ToArray()).Replace('+', '-').Replace('/', '_').TrimEnd('=');
        }
    }
}
