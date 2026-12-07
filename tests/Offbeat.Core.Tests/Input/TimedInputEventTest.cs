using NUnit.Framework;
using Offbeat.Core.Input;

namespace Offbeat.Core.Tests.Input
{
    [TestFixture]
    public class TimedInputEventTest
    {
        [Test]
        public void TestPressAndReleaseShareIdentity()
        {
            var down = new TimedInputEvent(1, 7, InputKind.KeyDown, 0x5A, 0x2C);
            var up = new TimedInputEvent(2, 7, InputKind.KeyUp, 0x5A, 0x2C);
            Assert.That(up.Identity, Is.EqualTo(down.Identity));
        }

        [Test]
        public void TestIdentitiesDontCollide()
        {
            var keyBySc = new TimedInputEvent(0, 1, InputKind.KeyDown, 0x01, 0x0001);
            var keyByVk = new TimedInputEvent(0, 1, InputKind.KeyDown, 0x01, 0);
            var leftButton = new TimedInputEvent(0, 1, InputKind.ButtonDown, (ushort)MouseButton.Left, 0);
            var otherDevice = new TimedInputEvent(0, 2, InputKind.KeyDown, 0x01, 0x0001);

            Assert.That(new[] { keyBySc.Identity, keyByVk.Identity, leftButton.Identity, otherDevice.Identity }, Is.Unique);
        }

        [TestCase(MouseButton.Left, 0x01)]
        [TestCase(MouseButton.Right, 0x02)]
        [TestCase(MouseButton.Middle, 0x04)]
        [TestCase(MouseButton.X1, 0x05)]
        [TestCase(MouseButton.X2, 0x06)]
        public void TestButtonVirtualKeys(MouseButton button, int vk)
        {
            Assert.That(new TimedInputEvent(0, 0, InputKind.ButtonDown, (ushort)button, 0).VirtualKey, Is.EqualTo(vk));
        }

        [Test]
        public void TestKeyVirtualKeyIsCode()
        {
            Assert.That(new TimedInputEvent(0, 0, InputKind.KeyUp, 0x5A, 0x2C).VirtualKey, Is.EqualTo(0x5A));
        }
    }
}
