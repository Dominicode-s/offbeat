using System.Collections.Generic;
using NUnit.Framework;
using Offbeat.Core.Input;

namespace Offbeat.Core.Tests.Input
{
    [TestFixture]
    public class PressBalancerTest
    {
        private const ushort vk_z = 0x5A, sc_z = 0x2C;

        private static TimedInputEvent key(InputKind kind, long time = 0) => new TimedInputEvent(time, 1, kind, vk_z, sc_z);

        private static TimedInputEvent button(InputKind kind) => new TimedInputEvent(0, 1, kind, (ushort)MouseButton.Left, 0);

        [Test]
        public void TestForegroundPressAndReleasePass()
        {
            var balancer = new PressBalancer();
            Assert.That(balancer.ShouldPass(key(InputKind.KeyDown), foreground: true), Is.True);
            Assert.That(balancer.ShouldPass(key(InputKind.KeyUp), foreground: true), Is.True);
            Assert.That(balancer.Held, Is.Zero);
        }

        [Test]
        public void TestBackgroundPressIsDropped()
        {
            var balancer = new PressBalancer();
            Assert.That(balancer.ShouldPass(key(InputKind.KeyDown), foreground: false), Is.False);
            Assert.That(balancer.ShouldPass(key(InputKind.KeyUp), foreground: false), Is.False, "its release is dropped too");
        }

        [Test]
        public void TestReleaseAfterFocusLossStillPasses()
        {
            // Press Z in Offbeat, Alt+Tab away, release Z in another app.
            var balancer = new PressBalancer();
            Assert.That(balancer.ShouldPass(key(InputKind.KeyDown), foreground: true), Is.True);
            Assert.That(balancer.ShouldPass(key(InputKind.KeyUp), foreground: false), Is.True);
        }

        [Test]
        public void TestOrphanReleaseIsDropped()
        {
            // The click that brings Offbeat to the front: its press happened in the background.
            var balancer = new PressBalancer();
            Assert.That(balancer.ShouldPass(button(InputKind.ButtonDown), foreground: false), Is.False);
            Assert.That(balancer.ShouldPass(button(InputKind.ButtonUp), foreground: true), Is.False);
        }

        [Test]
        public void TestReleaseLostInsertsSyntheticRelease()
        {
            var balancer = new PressBalancer();
            balancer.ShouldPass(key(InputKind.KeyDown, time: 10), foreground: true);
            balancer.ShouldPass(button(InputKind.ButtonDown), foreground: true);

            var releases = new List<TimedInputEvent>();
            // Z is physically up (release lost); the left button is still held.
            int n = balancer.ReleaseLost(vk => vk == 0x01, now: 500, releases);

            Assert.That(n, Is.EqualTo(1));
            Assert.That(releases, Is.EqualTo(new[] { new TimedInputEvent(500, 1, InputKind.KeyUp, vk_z, sc_z, TimedInputCaveats.SyntheticRelease) }));
            Assert.That(balancer.Held, Is.EqualTo(1));
            Assert.That(balancer.ShouldPass(key(InputKind.KeyUp), foreground: true), Is.False, "a late real release is now an orphan");
        }

        [Test]
        public void TestReleaseLostKeepsHeldKeys()
        {
            var balancer = new PressBalancer();
            balancer.ShouldPass(key(InputKind.KeyDown), foreground: true);

            var releases = new List<TimedInputEvent>();
            Assert.That(balancer.ReleaseLost(_ => true, 0, releases), Is.Zero);
            Assert.That(releases, Is.Empty);
            Assert.That(balancer.Held, Is.EqualTo(1));
        }
    }
}
