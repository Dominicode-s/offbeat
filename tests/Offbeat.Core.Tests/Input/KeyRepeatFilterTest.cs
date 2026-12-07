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

        [Test]
        public void TestForgetReleasedUnsticksLostReleases()
        {
            // Z held, then released on the lock screen: Raw Input never sees the release.
            var filter = new KeyRepeatFilter();
            filter.ShouldPass(key(InputKind.KeyDown, vk_z, sc_z));
            filter.ShouldPass(key(InputKind.KeyDown, vk_x, sc_x));

            // X is still physically held, Z isn't.
            Assert.That(filter.ForgetReleased(vk => vk == vk_x), Is.EqualTo(1));

            Assert.That(filter.ShouldPass(key(InputKind.KeyDown, vk_z, sc_z)), Is.True, "next real Z press isn't swallowed as a repeat");
            Assert.That(filter.ShouldPass(key(InputKind.KeyDown, vk_x, sc_x)), Is.False, "X is still held");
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
