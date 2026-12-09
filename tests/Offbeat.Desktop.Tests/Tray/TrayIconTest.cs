using System.Runtime.InteropServices;
using NUnit.Framework;
using Offbeat.Desktop.Tray;

namespace Offbeat.Desktop.Tests.Tray
{
    [TestFixture]
    public class TrayIconTest
    {
        private static byte alphaAt(byte[] pixels, int x, int y) => pixels[(y * TrayIconImage.SIZE + x) * 4 + 3];

        private static (byte R, byte G, byte B) colourAt(byte[] pixels, int x, int y)
        {
            int i = (y * TrayIconImage.SIZE + x) * 4;
            return (pixels[i + 2], pixels[i + 1], pixels[i]);
        }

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
            Assert.That(alphaAt(pixels, 16, 16), Is.EqualTo(255), "the tile");
            Assert.That(alphaAt(pixels, 0, 0), Is.Zero, "a rounded-off corner");
            Assert.That(colourAt(pixels, 25, 7), Is.EqualTo(((byte)0xF2, (byte)0xCC, (byte)0x4B)), "the accent square");
            Assert.That(colourAt(pixels, 7, 17), Is.EqualTo(((byte)0xEC, (byte)0xE6, (byte)0xDC)), "the ring");
            Assert.That(colourAt(pixels, 15, 17), Is.EqualTo(((byte)0x13, (byte)0x12, (byte)0x11)), "inside the ring");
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
