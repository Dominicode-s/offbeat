using System.Linq;
using NUnit.Framework;
using Offbeat.Core.Hardware;
using Offbeat.Core.Input;

namespace Offbeat.Core.Tests.Hardware
{
    [TestFixture]
    public class DeviceComparisonTest
    {
        private const long ms = 1_000_000;
        private const double beat_interval = 500 * ms;

        private static void tapAlong(DeviceComparison comparison, nint device, bool button, int fromBeat, int beats, long lateMs)
        {
            for (int b = fromBeat; b < fromBeat + beats; b++)
            {
                long beatTime = b * (long)beat_interval;
                var kind = button ? InputKind.ButtonDown : InputKind.KeyDown;
                comparison.Add(new TimedInputEvent(beatTime + lateMs * ms + (b % 2 == 0 ? ms : -ms), device, kind, button ? (ushort)MouseButton.Left : (ushort)0x5A, 0), b,
                    beatTime, beat_interval);
            }
        }

        [Test]
        public void TestComparesEachInputWithTheFirst()
        {
            var comparison = new DeviceComparison();
            tapAlong(comparison, 1, button: false, 0, 30, lateMs: 10); // keyboard
            tapAlong(comparison, 2, button: true, 30, 30, lateMs: 18); // pen: 8 ms later

            var inputs = comparison.Inputs;
            Assert.That(inputs.Select(i => (i.Device, i.IsButton, i.Stats.Count)), Is.EqualTo(new[] { ((nint)1, false, 26), ((nint)2, true, 26) }), "warm-up dropped for each");
            Assert.That(comparison.LatencyVersusFirst(inputs[0]), Is.Null, "the reference");
            Assert.That(comparison.LatencyVersusFirst(inputs[1])! / ms, Is.EqualTo(8).Within(0.01));
        }

        [Test]
        public void TestNeedsEnoughTaps()
        {
            var comparison = new DeviceComparison();
            tapAlong(comparison, 1, button: false, 0, 30, lateMs: 10);
            tapAlong(comparison, 2, button: true, 30, 10, lateMs: 18);
            Assert.That(comparison.LatencyVersusFirst(comparison.Inputs[1]), Is.Null);
        }

        [Test]
        public void TestReleasesIgnoredAndResettable()
        {
            var comparison = new DeviceComparison();
            comparison.Add(new TimedInputEvent(0, 1, InputKind.KeyUp, 0x5A, 0), 0, 0, beat_interval);
            Assert.That(comparison.Inputs, Is.Empty);
            tapAlong(comparison, 1, false, 0, 5, 0);
            comparison.Reset();
            Assert.That(comparison.Inputs, Is.Empty);
        }
    }
}
