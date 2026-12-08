using System;
using System.Collections.Generic;
using NUnit.Framework;
using Offbeat.Core.Audio;

namespace Offbeat.Core.Tests.Audio
{
    [TestFixture]
    public class ClickTrackTest
    {
        private const int rate = 48000;

        /// <summary>Renders <paramref name="totalFrames"/> mono frames in chunks of <paramref name="chunk"/>, as an audio callback would.</summary>
        private static float[] render(ClickTrack track, int totalFrames, int chunk)
        {
            var output = new float[totalFrames];
            var buffer = new float[chunk];

            for (int start = 0; start < totalFrames; start += chunk)
            {
                int n = Math.Min(chunk, totalFrames - start);
                track.Render(buffer.AsSpan(0, n), start);
                buffer.AsSpan(0, n).CopyTo(output.AsSpan(start));
            }

            return output;
        }

        /// <summary>Frames where a click starts: non-zero after at least 100 silent frames.</summary>
        private static List<long> onsets(float[] audio)
        {
            var result = new List<long>();
            int silent = 100;

            for (int i = 0; i < audio.Length; i++)
            {
                if (audio[i] != 0 && silent >= 100)
                    result.Add(i);
                silent = audio[i] == 0 ? silent + 1 : 0;
            }

            return result;
        }

        [TestCase(512)]
        [TestCase(441)]
        [TestCase(1)]
        [TestCase(100_000)]
        public void TestClicksStartExactlyOnScheduledFrames(int chunk)
        {
            // 137 BPM at 48 kHz: 21021.897... frames per beat, so rounding matters.
            var track = new ClickTrack(rate, channels: 1) { FirstBeatFrame = 1000, FramesPerBeat = rate * 60.0 / 137 };
            var audio = render(track, rate * 10, chunk);

            var found = onsets(audio);
            Assert.That(found, Has.Count.EqualTo(23));
            for (int beat = 0; beat < found.Count; beat++)
                Assert.That(found[beat], Is.EqualTo(track.FrameOfBeat(beat)), $"beat {beat}");
        }

        [Test]
        public void TestOnsetIsFullAmplitude()
        {
            var track = new ClickTrack(rate, channels: 1) { FirstBeatFrame = 10, FramesPerBeat = rate, AccentEvery = 0 };
            var audio = render(track, 100, 100);

            Assert.That(audio[9], Is.Zero);
            Assert.That(audio[10], Is.EqualTo(0.5f).Within(1e-6), "first sample of the click is its peak");
        }

        [Test]
        public void TestNoDriftAfterManyBeats()
        {
            var track = new ClickTrack(rate) { FirstBeatFrame = 0, FramesPerBeat = rate * 60.0 / 137 };
            const long beat = 1_000_000; // ~5 days at 137 BPM
            Assert.That(track.FrameOfBeat(beat), Is.EqualTo((long)Math.Round(beat * (rate * 60.0 / 137))));
        }

        [Test]
        public void TestClickSpanningChunksIsContinuous()
        {
            var whole = new ClickTrack(rate, channels: 1) { FirstBeatFrame = 500, FramesPerBeat = 5000 };
            var chunked = new ClickTrack(rate, channels: 1) { FirstBeatFrame = 500, FramesPerBeat = 5000 };

            Assert.That(render(chunked, 20000, 7), Is.EqualTo(render(whole, 20000, 20000)));
        }

        [Test]
        public void TestStereoChannelsMatch()
        {
            var track = new ClickTrack(rate, channels: 2) { FirstBeatFrame = 0, FramesPerBeat = 1000 };
            var buffer = new float[200];
            track.Render(buffer, 0);

            for (int f = 0; f < 100; f++)
                Assert.That(buffer[f * 2 + 1], Is.EqualTo(buffer[f * 2]));
            Assert.That(buffer[0], Is.Not.Zero);
        }

        [Test]
        public void TestAccents()
        {
            var track = new ClickTrack(rate, channels: 1) { FirstBeatFrame = 0, FramesPerBeat = 10_000, AccentEvery = 4 };
            var audio = render(track, 50_000, 50_000);

            Assert.That(audio[0], Is.EqualTo(0.7f).Within(1e-6), "beat 0 accented");
            Assert.That(audio[10_000], Is.EqualTo(0.5f).Within(1e-6));
            Assert.That(audio[40_000], Is.EqualTo(0.7f).Within(1e-6), "beat 4 accented");
        }

        [Test]
        public void TestSilentUntilScheduled()
        {
            var track = new ClickTrack(rate);
            var buffer = new float[1000];
            buffer.AsSpan().Fill(1);
            track.Render(buffer, 0);

            Assert.That(buffer, Is.All.Zero, "renders silence (and clears stale data) when nothing is scheduled");
        }

        [Test]
        public void TestBeatsBeforeBufferStillRingInto()
        {
            // Beat at 990; render from 1000: the tail of the click must still be there.
            var track = new ClickTrack(rate, channels: 1) { FirstBeatFrame = 990, FramesPerBeat = 100_000, AccentEvery = 0 };
            var buffer = new float[10];
            track.Render(buffer, 1000);

            var expected = ClickSound.Create(rate, 1500, 0.5f);
            Assert.That(buffer[0], Is.EqualTo(expected[10]));
        }

        [TestCase(512)]
        [TestCase(1)]
        public void TestHitSoundsStartOnTheirFrameWithoutBeats(int chunk)
        {
            var track = new ClickTrack(rate, channels: 1);
            track.PlayHit(1000);
            track.PlayHit(30_000);

            var audio = render(track, 40_000, chunk);
            var expected = ClickSound.Create(rate, 900, 0.45f, 0.04, 0.008);

            Assert.That(onsets(audio), Is.EqualTo(new long[] { 1000, 30_000 }));
            Assert.That(audio.AsSpan(1000, expected.Length).ToArray(), Is.EqualTo(expected), "whole, across chunks");
        }

        [Test]
        public void TestBeatGainLeavesHitsAlone()
        {
            var track = new ClickTrack(rate, channels: 1) { FirstBeatFrame = 0, FramesPerBeat = 10_000, AccentEvery = 0, BeatGain = 0 };
            track.PlayHit(5000);

            var audio = render(track, 20_000, 512);

            Assert.That(onsets(audio), Is.EqualTo(new long[] { 5000 }), "beats silent, hit plays");

            track = new ClickTrack(rate, channels: 1) { FirstBeatFrame = 0, FramesPerBeat = 10_000, AccentEvery = 0, BeatGain = 0.5f };
            Assert.That(render(track, 100, 100)[0], Is.EqualTo(0.25f).Within(1e-6), "half volume");
        }

        [Test]
        public void TestOverlappingHitsAddUpAndOldestDropWhenFull()
        {
            var track = new ClickTrack(rate, channels: 1);
            for (int i = 0; i < ClickTrack.MAX_HITS + 4; i++)
                track.PlayHit(100);

            var audio = render(track, 200, 200);
            Assert.That(audio[100], Is.EqualTo(0.45f * ClickTrack.MAX_HITS).Within(1e-4));
        }
    }
}
