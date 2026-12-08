using System;
using System.Buffers.Binary;
using NUnit.Framework;
using Offbeat.Core.Input;
using Offbeat.Desktop.Input;

namespace Offbeat.Desktop.Tests.Input
{
    [TestFixture]
    public class RawInputParserTest
    {
        private const long time = 123_456_789;
        private static readonly nint device = unchecked((nint)0x1234_5678_9ABC);

        private static byte[] keyboard(ushort makeCode, ushort flags, ushort vKey)
        {
            byte[] b = new byte[RawInputParser.HEADER_SIZE + 16];
            BinaryPrimitives.WriteUInt32LittleEndian(b, Native.RIM_TYPEKEYBOARD);
            BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(4), (uint)b.Length);
            BinaryPrimitives.WriteInt64LittleEndian(b.AsSpan(8), device);
            var data = b.AsSpan(RawInputParser.HEADER_SIZE);
            BinaryPrimitives.WriteUInt16LittleEndian(data, makeCode);
            BinaryPrimitives.WriteUInt16LittleEndian(data[2..], flags);
            BinaryPrimitives.WriteUInt16LittleEndian(data[6..], vKey);
            return b;
        }

        private static byte[] mouse(ushort buttonFlags)
        {
            byte[] b = new byte[RawInputParser.HEADER_SIZE + 24];
            BinaryPrimitives.WriteUInt32LittleEndian(b, Native.RIM_TYPEMOUSE);
            BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(4), (uint)b.Length);
            BinaryPrimitives.WriteInt64LittleEndian(b.AsSpan(8), device);
            BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(RawInputParser.HEADER_SIZE + 4), buttonFlags);
            return b;
        }

        private static TimedInputEvent[] parse(byte[] raw)
        {
            var output = new TimedInputEvent[RawInputParser.MAX_EVENTS];
            int n = RawInputParser.Parse(raw, time, output);
            return output[..n];
        }

        [Test]
        public void TestKeyDown()
        {
            var events = parse(keyboard(0x2C, 0, 0x5A)); // Z
            Assert.That(events, Is.EqualTo(new[] { new TimedInputEvent(time, device, InputKind.KeyDown, 0x5A, 0x2C) }));
        }

        [Test]
        public void TestKeyUp()
        {
            var events = parse(keyboard(0x2C, 0x01, 0x5A));
            Assert.That(events[0].Kind, Is.EqualTo(InputKind.KeyUp));
        }

        [Test]
        public void TestExtendedKeys()
        {
            // Right Ctrl: make code 0x1D with the E0 prefix; left Ctrl is plain 0x1D.
            Assert.That(parse(keyboard(0x1D, 0x02, 0x11))[0].ScanCode, Is.EqualTo(0xE01D));
            Assert.That(parse(keyboard(0x1D, 0x00, 0x11))[0].ScanCode, Is.EqualTo(0x001D));
            Assert.That(parse(keyboard(0x1D, 0x04 | 0x01, 0x13))[0].ScanCode, Is.EqualTo(0xE11D), "E1 (Pause)");
        }

        [Test]
        public void TestIgnoresFakeKeysAndOverrun()
        {
            Assert.That(parse(keyboard(0x2A, 0x02, 0xFF)), Is.Empty, "fake virtual key 0xFF");
            Assert.That(parse(keyboard(0xFF, 0, 0x00)), Is.Empty, "keyboard overrun");
        }

        [Test]
        public void TestMouseButtons()
        {
            var events = parse(mouse(0x0001)); // left down
            Assert.That(events, Is.EqualTo(new[] { new TimedInputEvent(time, device, InputKind.ButtonDown, (ushort)MouseButton.Left, 0) }));

            Assert.That(parse(mouse(0x0008))[0], Is.EqualTo(new TimedInputEvent(time, device, InputKind.ButtonUp, (ushort)MouseButton.Right, 0)));
            Assert.That(parse(mouse(0x0100))[0].Code, Is.EqualTo((ushort)MouseButton.X2));
        }

        [Test]
        public void TestSeveralTransitionsInOneReport()
        {
            // Left down + left up + X1 down in a single report; down before up for the same button.
            var events = parse(mouse(0x0001 | 0x0002 | 0x0040));
            Assert.That(events, Has.Length.EqualTo(3));
            Assert.That(events[0], Is.EqualTo(new TimedInputEvent(time, device, InputKind.ButtonDown, (ushort)MouseButton.Left, 0)));
            Assert.That(events[1], Is.EqualTo(new TimedInputEvent(time, device, InputKind.ButtonUp, (ushort)MouseButton.Left, 0)));
            Assert.That(events[2], Is.EqualTo(new TimedInputEvent(time, device, InputKind.ButtonDown, (ushort)MouseButton.X1, 0)));
        }

        [Test]
        public void TestAllTransitionsFit()
        {
            Assert.That(parse(mouse(0x03FF)), Has.Length.EqualTo(RawInputParser.MAX_EVENTS));
        }

        [Test]
        public void TestMovementAndWheelOnlyProduceNothing()
        {
            Assert.That(parse(mouse(0)), Is.Empty, "movement");
            Assert.That(parse(mouse(0x0400)), Is.Empty, "vertical wheel");
        }

        [Test]
        public void TestRejectsShortOrUnknownInput()
        {
            Assert.That(parse(new byte[10]), Is.Empty);
            Assert.That(parse(keyboard(0x2C, 0, 0x5A)[..(RawInputParser.HEADER_SIZE + 4)]), Is.Empty);

            byte[] hid = keyboard(0x2C, 0, 0x5A);
            BinaryPrimitives.WriteUInt32LittleEndian(hid, 2); // RIM_TYPEHID
            Assert.That(parse(hid), Is.Empty);
        }

        [Test]
        public void TestOutputSmallerThanEvents()
        {
            var output = new TimedInputEvent[2];
            Assert.That(RawInputParser.Parse(mouse(0x03FF), time, output), Is.EqualTo(2));
            Assert.That(RawInputParser.Parse(keyboard(0x2C, 0, 0x5A), time, Span<TimedInputEvent>.Empty), Is.Zero);
        }
    }
}
