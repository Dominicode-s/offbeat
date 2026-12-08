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

        private static TimedInputEvent down(long t, ushort code = 0x5A, nint device = 1) => new TimedInputEvent(t, device, InputKind.KeyDown, code, 0);

        private static TimedInputEvent up(long t, ushort code = 0x5A, nint device = 1) => new TimedInputEvent(t, device, InputKind.KeyUp, code, 0);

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
        public void TestRepeatsIgnored()
        {
            var check = new KeyCheck();
            check.Add(down(0));
            check.Add(down(30 * ms)); // auto-repeat while held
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

        /// <summary>
        /// Presses and releases at human times, each delivered on the device's next report, then with delivery jitter, a share
        /// delayed further (a busy input thread), and the USB clock drifting against the system's.
        /// </summary>
        private static System.Collections.Generic.List<long> deviceTimes(int hz, int events, long jitterNanos, double delayedShare, double driftPpm, int seed)
        {
            long period = 1_000_000_000L / hz;
            var random = new Random(seed);
            var times = new System.Collections.Generic.List<long>();
            long human = 5_000_000_000L;
            for (int i = 0; i < events; i++)
            {
                human += random.Next(40, 400) * ms;
                long report = (human / period + 1) * period + 123_456; // the grid's phase is arbitrary
                long delivered = report + (long)(report * driftPpm / 1e6) + random.NextInt64(0, jitterNanos + 1);
                if (random.NextDouble() < delayedShare)
                    delivered += random.NextInt64(300_000, 2_000_000);
                times.Add(delivered);
            }

            return times;
        }

        [TestCase(125)]
        [TestCase(250)]
        [TestCase(500)]
        [TestCase(1000)]
        public void TestPollingRate(int hz)
        {
            var estimate = PollingEstimate.From(deviceTimes(hz, 120, 50_000, 0, 0, hz));
            Assert.That(estimate.Hz, Is.EqualTo(hz).Within(0.01));
        }

        [TestCase(125, 1)]
        [TestCase(1000, 2)]
        [TestCase(1000, 3)]
        public void TestPollingRateThroughRealisticNoise(int hz, int seed)
        {
            // 0.1 ms jitter, a sixth delayed by a busy thread, 100 ppm drift over minutes of presses.
            var times = deviceTimes(hz, 400, 100_000, 1.0 / 6, 100, seed);
            Assert.That(times[^1] - times[0], Is.GreaterThan(60_000_000_000L));
            Assert.That(PollingEstimate.From(times).Hz, Is.EqualTo(hz).Within(0.01));
        }

        [Test]
        public void TestAFasterDeviceIsNeverTakenForASlowerOne()
        {
            for (int seed = 0; seed < 200; seed++)
            {
                var estimate = PollingEstimate.From(deviceTimes(1000, 70, 50_000, 0, 0, seed));
                Assert.That(estimate.PeriodNanos, Is.EqualTo(1_000_000), $"seed {seed}");
            }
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
            var estimate = PollingEstimate.From(Enumerable.Range(0, 30).Select(i => i * 8 * ms).ToList());
            Assert.That(estimate.IsEnough, Is.False);
            Assert.That(estimate.PeriodNanos, Is.Null);
        }

        [Test]
        public void TestLongPausesAreLeftOut()
        {
            var times = Enumerable.Range(0, 100).Select(i => i * 5_000 * ms).ToList(); // 5 s apart
            Assert.That(PollingEstimate.From(times).Gaps, Is.Zero);
        }

        [Test]
        public void TestLeftAndRightShiftAreDifferentKeys()
        {
            var check = new KeyCheck();
            var rollover = new RolloverCheck();
            var events = new[]
            {
                new TimedInputEvent(0, 1, InputKind.KeyDown, 0x10, 0x2A), // left
                new TimedInputEvent(30 * ms, 1, InputKind.KeyDown, 0x10, 0x36), // right
                new TimedInputEvent(60 * ms, 1, InputKind.KeyUp, 0x10, 0x2A),
                new TimedInputEvent(65 * ms, 1, InputKind.KeyDown, 0x10, 0x2A), // a real re-press, 5 ms later: the other Shift's still down
            };
            foreach (var e in events)
            {
                check.Add(e);
                rollover.Add(e);
            }

            Assert.That(check.Keys.Select(k => (k.ScanCode, k.Presses)), Is.EquivalentTo(new[] { ((ushort)0x2A, 2), ((ushort)0x36, 1) }));
            Assert.That(rollover.MostHeld, Is.EqualTo(2));
        }

        [Test]
        public void TestSyntheticReleaseThenRealPress()
        {
            var check = new KeyCheck();
            check.Add(down(0));
            check.Add(new TimedInputEvent(5_000 * ms, 1, InputKind.KeyUp, 0x5A, 0, TimedInputCaveats.SyntheticRelease));
            check.Add(down(6_000 * ms));
            check.Add(up(6_050 * ms));
            var z = check.Keys.Single();
            Assert.That((z.Presses, z.Chatter, z.ShortestHoldNanos, z.ShortestGapNanos), Is.EqualTo((2, 0, 50 * ms, (long?)null)));
        }

        [Test]
        public void TestRolloverIsPerKeyboard()
        {
            var check = new RolloverCheck();
            check.Add(down(0, 0x41, device: 1));
            check.Add(down(0, 0x53, device: 1));
            check.Add(down(0, 0x44, device: 2));
            Assert.That(check.MostHeld, Is.EqualTo(2));
            Assert.That(check.Held, Has.Count.EqualTo(3));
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
            Assert.That(check.MostHeldKeys.Select(k => k.Code), Is.EqualTo(new ushort[] { 0x41, 0x53, 0x44, 0x46 }));
            Assert.That(check.Held.Select(h => h.Code), Is.EqualTo(new ushort[] { 0x41, 0x44, 0x46, 0x47 }));

            check.Reset();
            Assert.That(check.MostHeld, Is.Zero);
        }
    }
}
