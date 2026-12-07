using NUnit.Framework;
using Offbeat.Core.Input;

namespace Offbeat.Core.Tests.Input
{
    [TestFixture]
    public class KeyRepeatFilterTest
    {
        private const ushort vk_z = 0x5A, sc_z = 0x2C, vk_x = 0x58, sc_x = 0x2D;

        private static TimedInputEvent key(InputKind kind, ushort vk, ushort sc, nint device = 1) => new TimedInputEvent(0, device, kind, vk, sc);

        [Test]
        public void TestHeldKeyIsOnePress()
        {
            var filter = new KeyRepeatFilter();

            Assert.That(filter.ShouldPass(key(InputKind.KeyDown, vk_z, sc_z)), Is.True);
            Assert.That(filter.ShouldPass(key(InputKind.KeyDown, vk_z, sc_z)), Is.False, "auto-repeat");
            Assert.That(filter.ShouldPass(key(InputKind.KeyDown, vk_z, sc_z)), Is.False, "auto-repeat");
            Assert.That(filter.ShouldPass(key(InputKind.KeyUp, vk_z, sc_z)), Is.True);
            Assert.That(filter.ShouldPass(key(InputKind.KeyDown, vk_z, sc_z)), Is.True, "new press after release");
        }

        [Test]
        public void TestKeysAreIndependent()
        {
            var filter = new KeyRepeatFilter();

            Assert.That(filter.ShouldPass(key(InputKind.KeyDown, vk_z, sc_z)), Is.True);
            Assert.That(filter.ShouldPass(key(InputKind.KeyDown, vk_x, sc_x)), Is.True);
            Assert.That(filter.ShouldPass(key(InputKind.KeyUp, vk_z, sc_z)), Is.True);
            Assert.That(filter.ShouldPass(key(InputKind.KeyDown, vk_x, sc_x)), Is.False, "X is still held");
        }

        [Test]
        public void TestSameKeyOnTwoKeyboardsIsTwoKeys()
        {
            var filter = new KeyRepeatFilter();

            Assert.That(filter.ShouldPass(key(InputKind.KeyDown, vk_z, sc_z, device: 1)), Is.True);
            Assert.That(filter.ShouldPass(key(InputKind.KeyDown, vk_z, sc_z, device: 2)), Is.True);
        }

        [Test]
        public void TestReleaseWithoutPressPasses()
        {
            // e.g. a key held down before Offbeat started.
            Assert.That(new KeyRepeatFilter().ShouldPass(key(InputKind.KeyUp, vk_z, sc_z)), Is.True);
        }

        [Test]
        public void TestFallsBackToVirtualKeyWithoutScanCode()
        {
            var filter = new KeyRepeatFilter();

            Assert.That(filter.ShouldPass(key(InputKind.KeyDown, vk_z, 0)), Is.True);
            Assert.That(filter.ShouldPass(key(InputKind.KeyDown, vk_x, 0)), Is.True, "different virtual keys must not collide when scan codes are 0");
            Assert.That(filter.ShouldPass(key(InputKind.KeyDown, vk_z, 0)), Is.False);
        }

        [Test]
        public void TestButtonsAlwaysPass()
        {
            var filter = new KeyRepeatFilter();
            var down = new TimedInputEvent(0, 1, InputKind.ButtonDown, (ushort)MouseButton.Left, 0);

            Assert.That(filter.ShouldPass(down), Is.True);
            Assert.That(filter.ShouldPass(down), Is.True);
        }

        private static TimedInputEvent keyAt(InputKind kind, ushort vk, ushort sc, long time) => new TimedInputEvent(time, 1, kind, vk, sc);

        private const long quiet = KeyRepeatFilter.QUIET_NANOS;

        [Test]
        public void TestForgetReleasedUnsticksLostReleases()
        {
            // Z and X pressed; Z is then released on the lock screen, so Raw Input never sees the release.
            var filter = new KeyRepeatFilter();
            filter.ShouldPass(keyAt(InputKind.KeyDown, vk_z, sc_z, 0));
            filter.ShouldPass(keyAt(InputKind.KeyDown, vk_x, sc_x, 0));

            // X is still physically held, Z isn't.
            Assert.That(filter.ForgetReleased(vk => vk == vk_x, now: quiet), Is.EqualTo(1));

            Assert.That(filter.ShouldPass(keyAt(InputKind.KeyDown, vk_z, sc_z, quiet)), Is.True, "next real Z press isn't swallowed as a repeat");
            Assert.That(filter.ShouldPass(keyAt(InputKind.KeyDown, vk_x, sc_x, quiet)), Is.False, "X is still held");
        }

        [Test]
        public void TestRecentlyActiveKeysAreNeverForgotten()
        {
            // Keys whose physical state reads wrong (e.g. numpad with NumLock on): GetAsyncKeyState says "up"
            // while the key is really held. Within the quiet period that must not count as a release.
            var filter = new KeyRepeatFilter();
            filter.ShouldPass(keyAt(InputKind.KeyDown, vk_z, sc_z, 0));

            Assert.That(filter.ForgetReleased(_ => false, now: quiet - 1), Is.Zero, "a quick tap in progress");

            // Held long enough to auto-repeat: every repeat refreshes it.
            Assert.That(filter.ShouldPass(keyAt(InputKind.KeyDown, vk_z, sc_z, quiet - 1)), Is.False, "repeat");
            Assert.That(filter.ForgetReleased(_ => false, now: quiet + 100), Is.Zero, "still repeating");
            Assert.That(filter.ShouldPass(keyAt(InputKind.KeyDown, vk_z, sc_z, quiet + 200)), Is.False, "still a repeat, not a phantom press");
        }

        [Test]
        public void TestKeysWithoutVirtualKeyAreNeverForgotten()
        {
            var filter = new KeyRepeatFilter();
            filter.ShouldPass(keyAt(InputKind.KeyDown, 0, sc_z, 0));
            Assert.That(filter.ForgetReleased(_ => false, now: quiet * 10), Is.Zero);
        }

        [Test]
        public void TestKeysWithoutVirtualKeyFallBackToLongTimeout()
        {
            var filter = new KeyRepeatFilter();
            filter.ShouldPass(keyAt(InputKind.KeyDown, 0, sc_z, 0));
            Assert.That(filter.ForgetReleased(_ => true, now: KeyRepeatFilter.UNCHECKABLE_QUIET_NANOS), Is.EqualTo(1));
        }

        [Test]
        public void TestIsHeld()
        {
            var filter = new KeyRepeatFilter();
            var down = keyAt(InputKind.KeyDown, vk_z, sc_z, 0);
            filter.ShouldPass(down);

            Assert.That(filter.IsHeld(down.Identity), Is.True);
            filter.ForgetReleased(_ => false, quiet * 2);
            Assert.That(filter.IsHeld(down.Identity), Is.False);
            Assert.That(filter.IsHeld((99, 99)), Is.False, "unknown key");
        }

        [Test]
        public void TestResetForgetsHeldKeys()
        {
            var filter = new KeyRepeatFilter();
            filter.ShouldPass(key(InputKind.KeyDown, vk_z, sc_z));
            filter.Reset();

            Assert.That(filter.ShouldPass(key(InputKind.KeyDown, vk_z, sc_z)), Is.True);
        }
    }
}
