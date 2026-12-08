using System;
using System.Linq;
using NUnit.Framework;
using Offbeat.Core.Drills;

namespace Offbeat.Core.Tests.Drills
{
    [TestFixture]
    public class DrillRandomTest
    {
        // From an independent implementation of the published reference code (Blackman & Vigna), seeded through SplitMix64.
        [TestCase(0UL, 0x99ec5f36cb75f2b4UL, 0xbf6e1f784956452aUL, 0x1a5f849d4933e6e0UL, 0x6aa594f1262d2d2cUL)]
        [TestCase(1UL, 0xb3f2af6d0fc710c5UL, 0x853b559647364ceaUL, 0x92f89756082a4514UL, 0x642e1c7bc266a3a7UL)]
        [TestCase(0xDEADBEEFUL, 0xc5555444a74d7e83UL, 0x65c30d37b4b16e38UL, 0x54f773200a4efa23UL, 0x429aed75fb958af7UL)]
        [TestCase(ulong.MaxValue, 0x8f5520d52a7ead08UL, 0xc476a018caa1802dUL, 0x81de31c0d260469eUL, 0xbf658d7e065f3c2fUL)]
        public void TestMatchesReference(ulong seed, ulong a, ulong b, ulong c, ulong d)
        {
            var random = new DrillRandom(seed);
            Assert.That(new[] { random.NextUInt64(), random.NextUInt64(), random.NextUInt64(), random.NextUInt64() }, Is.EqualTo(new[] { a, b, c, d }));
        }

        [Test]
        public void TestSplitMix64MatchesPublishedVector()
        {
            ulong state = 1234567;
            Assert.That(DrillRandom.SplitMix64(ref state), Is.EqualTo(6457827717110365317UL));
            Assert.That(DrillRandom.SplitMix64(ref state), Is.EqualTo(3203168211198807973UL));
            Assert.That(DrillRandom.SplitMix64(ref state), Is.EqualTo(9817491932198370423UL));
        }

        [Test]
        public void TestNextIntStaysInRangeAndCoversIt()
        {
            var random = new DrillRandom(42);
            var counts = new int[7];

            for (int i = 0; i < 70_000; i++)
                counts[random.NextInt(7)]++;

            // Each bucket expects 10,000; a 5-sigma band is about ±475.
            Assert.That(counts, Has.All.InRange(9_500, 10_500));
        }

        [Test]
        public void TestNextIntInclusiveRange()
        {
            var random = new DrillRandom(7);
            var seen = Enumerable.Range(0, 2_000).Select(_ => random.NextInt(3, 7)).Distinct().Order().ToArray();
            Assert.That(seen, Is.EqualTo(new[] { 3, 4, 5, 6, 7 }));
        }

        [Test]
        public void TestNextIntOfOneIsZero()
        {
            var random = new DrillRandom(9);
            Assert.That(Enumerable.Range(0, 100).Select(_ => random.NextInt(1)), Has.All.Zero);
            Assert.Throws<ArgumentOutOfRangeException>(() => random.NextInt(0));
            Assert.Throws<ArgumentOutOfRangeException>(() => random.NextInt(5, 4));
        }
    }
}
