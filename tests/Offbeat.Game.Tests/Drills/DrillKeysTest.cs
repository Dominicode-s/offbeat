using NUnit.Framework;
using Offbeat.Core.Drills;
using Offbeat.Core.Input;
using Offbeat.Game.Drills;

namespace Offbeat.Game.Tests.Drills
{
    [TestFixture]
    public class DrillKeysTest
    {
        private static TimedInputEvent key(ushort vk, bool down = true) => new TimedInputEvent(0, 1, down ? InputKind.KeyDown : InputKind.KeyUp, vk, 0);

        private static TimedInputEvent button(MouseButton b) => new TimedInputEvent(0, 2, InputKind.ButtonDown, (ushort)b, 0);

        [Test]
        public void TestDefaultKeysAndMouseButtons()
        {
            var keys = DrillKeys.DEFAULT;
            Assert.That(keys.Map(key(DrillKeys.VK_Z)), Is.EqualTo(TapKey.Primary));
            Assert.That(keys.Map(key(DrillKeys.VK_X)), Is.EqualTo(TapKey.Secondary));
            Assert.That(keys.Map(button(MouseButton.Left)), Is.EqualTo(TapKey.Primary));
            Assert.That(keys.Map(button(MouseButton.Right)), Is.EqualTo(TapKey.Secondary));
        }

        [Test]
        public void TestEverythingElseIgnored()
        {
            var keys = DrillKeys.DEFAULT;
            Assert.That(keys.Map(key(DrillKeys.VK_Z, down: false)), Is.Null, "releases");
            Assert.That(keys.Map(key(0x41)), Is.Null, "other keys");
            Assert.That(keys.Map(button(MouseButton.Middle)), Is.Null);
        }

        [Test]
        public void TestFromProfile()
        {
            var keys = DrillKeys.From(new ushort[] { 0x44, 0x46 }); // D, F
            Assert.That(keys.Map(key(0x44)), Is.EqualTo(TapKey.Primary));
            Assert.That(keys.Map(key(0x46)), Is.EqualTo(TapKey.Secondary));
            Assert.That(keys.Map(key(DrillKeys.VK_Z)), Is.Null);
            Assert.That(keys.Describe(), Is.EqualTo("D F"));

            var symbols = DrillKeys.From(new ushort[] { 0xBA, 0xBF });
            Assert.That(symbols.PrimaryName, Is.EqualTo("key BA"));
            Assert.That(symbols.SecondaryName, Is.EqualTo("key BF"));

            Assert.That(DrillKeys.From(new ushort[] { 0x44 }), Is.SameAs(DrillKeys.DEFAULT), "needs two");
            Assert.That(DrillKeys.From(new ushort[] { 0x44, 0x44 }), Is.SameAs(DrillKeys.DEFAULT), "two different");
        }
    }
}
