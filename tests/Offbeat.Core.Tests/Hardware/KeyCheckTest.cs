using System;
using System.Linq;
using NUnit.Framework;
using Offbeat.Core.Hardware;
using Offbeat.Core.Input;

namespace Offbeat.Core.Tests.Hardware
{
    [TestFixture]
    public class KeyCheckTest
    {
        private const long ms = 1_000_000;

        private static TimedInputEvent down(long t, ushort code = 0x5A, nint device = 1) => new TimedInputEvent(t, device, InputKind.KeyDown, code, 0x2C);

        private static TimedInputEvent up(long t, ushort code = 0x5A, nint device = 1) => new TimedInputEvent(t, device, InputKind.KeyUp, code, 0x2C);

        [Test]
        public void TestCleanTapsHaveNoChatter()
        {
            var check = new KeyCheck();
            for (int i = 0; i < 20; i++)
            {
                check.Add(down(i * 150 * ms));
                check.Add(up(i * 150 * ms + 60 * ms));
            }

            var z = check.Keys.Single();
            Assert.That((z.Presses, z.Chatter, z.ShortestGapNanos, z.ShortestHoldNanos), Is.EqualTo((20, 0, 90 * ms, 60 * ms)));
        }

        [Test]
        public void TestBouncesAreChatter()
        {
            var check = new KeyCheck();
            check.Add(down(0));
            check.Add(up(40 * ms));
            check.Add(down(43 * ms)); // 3 ms after the release: a bounce
            check.Add(up(60 * ms));
            check.Add(down(200 * ms));
            check.Add(up(250 * ms));

            var z = check.Keys.Single();
            Assert.That((z.Presses, z.Chatter, z.ShortestGapNanos), Is.EqualTo((3, 1, 3 * ms)));
        }

        [Test]
        public void TestRepeatsAndSyntheticReleasesIgnored()
        {
            var check = new KeyCheck();
            check.Add(down(0));
            check.Add(down(30 * ms)); // auto-repeat while held
            check.Add(new TimedInputEvent(40 * ms, 1, InputKind.KeyUp, 0x5A, 0x2C, TimedInputCaveats.SyntheticRelease));
            check.Add(up(50 * ms));
            Assert.That(check.Keys.Single().Presses, Is.EqualTo(1));
            Assert.That(check.Keys.Single().ShortestHoldNanos, Is.EqualTo(50 * ms));
        }

        [Test]
        public void TestKeysAreSeparatePerDevice()
        {
            var check = new KeyCheck();
            check.Add(down(0, device: 1));
            check.Add(down(1 * ms, device: 2));
            check.Add(new TimedInputEvent(2 * ms, 3, InputKind.ButtonDown, (ushort)MouseButton.Left, 0));
            Assert.That(check.Keys, Has.Count.EqualTo(3));
            Assert.That(check.Keys.Count(k => k.IsButton), Is.EqualTo(1));
        }

        [TestCase(125)]
        [TestCase(250)]
        [TestCase(500)]
        [TestCase(1000)]
        public void TestPollingRate(int hz)
        {
            long period = 1_000_000_000L / hz;
            var random = new Random(hz);

            // Presses at human times, each landing on the device's next report, with up to 50 µs of delivery jitter.
            var times = Enumerable.Range(0, 60).Select(i =>
            {
                long human = 5_000_000_000L + i * 137 * ms + random.Next(0, 40) * ms;
                long report = (human / period + 1) * period + 123_456; // the grid's phase is arbitrary
                return report + random.Next(0, 50_000);
            }).ToList();

            var estimate = PollingEstimate.From(times);
            Assert.That(estimate.PeriodNanos, Is.EqualTo(period));
            Assert.That(estimate.Hz, Is.EqualTo(hz).Within(0.01));
        }

        [Test]
        public void TestUnquantisedTimesGiveNoEstimate()
        {
            var random = new Random(5);
            var times = Enumerable.Range(0, 200).Select(i => i * 137 * ms + random.NextInt64(0, 10 * ms)).ToList();
            Assert.That(PollingEstimate.From(times).PeriodNanos, Is.Null);
        }

        [Test]
        public void TestTooFewEvents()
        {
            var estimate = PollingEstimate.From(Enumerable.Range(0, 10).Select(i => i * 8 * ms).ToList());
            Assert.That(estimate.IsEnough, Is.False);
            Assert.That(estimate.PeriodNanos, Is.Null);
        }

        [Test]
        public void TestRollover()
        {
            var check = new RolloverCheck();
            foreach (ushort code in new ushort[] { 0x41, 0x53, 0x44, 0x46 })
                check.Add(down(0, code));
            check.Add(down(1, 0x41)); // repeat
            check.Add(up(2, 0x53));
            check.Add(down(3, 0x47));

            Assert.That(check.MostHeld, Is.EqualTo(4));
            Assert.That(check.MostHeldKeys, Is.EqualTo(new ushort[] { 0x41, 0x53, 0x44, 0x46 }));
            Assert.That(check.Held.Select(h => h.Code), Is.EqualTo(new ushort[] { 0x41, 0x44, 0x46, 0x47 }));

            check.Reset();
            Assert.That(check.MostHeld, Is.Zero);
        }
    }
}
