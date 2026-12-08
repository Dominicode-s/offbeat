using System.Runtime.InteropServices;
using NUnit.Framework;
using Offbeat.Desktop.Tray;

namespace Offbeat.Desktop.Tests.Tray
{
    [TestFixture]
    public class TrayIconTest
    {
        private static byte alphaAt(byte[] pixels, int x, int y) => pixels[(y * TrayIconImage.SIZE + x) * 4 + 3];

        [Test]
        [Platform("Win")]
        [System.Runtime.Versioning.SupportedOSPlatform("windows")]
        public void TestStopsCleanly()
        {
            // No icon is added: the window, thread and message loop only.
            var tray = TrayIcon.Start(showIcon: false);
            Assert.That(tray.IsRunning, Is.True);
            Assert.That(tray.IsShown, Is.False);

            var watch = System.Diagnostics.Stopwatch.StartNew();
            tray.Dispose();
            Assert.That(tray.IsRunning, Is.False, "the message loop ended");
            Assert.That(watch.ElapsedMilliseconds, Is.LessThan(1000), "without waiting out the join timeout");

            Assert.DoesNotThrow(tray.Dispose, "twice is fine");
        }

        [Test]
        public void TestIconPicture()
        {
            var pixels = TrayIconImage.Pixels();
            Assert.That(pixels, Has.Length.EqualTo(TrayIconImage.SIZE * TrayIconImage.SIZE * 4));
            Assert.That(alphaAt(pixels, 10, 20), Is.EqualTo(255), "the disc");
            Assert.That(alphaAt(pixels, 0, 0), Is.Zero, "outside it");
            Assert.That(alphaAt(pixels, 20, 11), Is.Zero, "the beat knocked out");
            Assert.That((pixels[(20 * 32 + 10) * 4 + 2], pixels[(20 * 32 + 10) * 4 + 1], pixels[(20 * 32 + 10) * 4]), Is.EqualTo(((byte)0xF2, (byte)0xCC, (byte)0x4B)), "accent colour");
        }

        [Test]
        public unsafe void TestNotifyIconDataMatchesWindows()
        {
            // NOTIFYICONDATAW on 64-bit Windows (Vista and later layout) is 976 bytes.
            Assert.That(sizeof(TrayNative.NOTIFYICONDATAW), Is.EqualTo(976));
            Assert.That(Marshal.OffsetOf<TrayNative.NOTIFYICONDATAW>(nameof(TrayNative.NOTIFYICONDATAW.Icon)).ToInt32(), Is.EqualTo(32));
        }
    }
}
