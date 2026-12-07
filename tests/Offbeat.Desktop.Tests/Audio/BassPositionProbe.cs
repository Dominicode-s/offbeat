using System;
using System.Collections.Generic;
using System.Linq;
using ManagedBass;
using NUnit.Framework;
using Offbeat.Core.Timing;

namespace Offbeat.Desktop.Tests.Audio
{
    /// <summary>
    /// Measures how BASS's playback position advances against <see cref="Clock"/>, with BASS configured like
    /// osu-framework does. Plays silence at zero volume. Explicit: a measurement tool, not a regression test.
    /// </summary>
    [TestFixture]
    [Explicit("Measurement probe; run manually.")]
    public class BassPositionProbe
    {
        [TestCase(0)]
        [TestCase(1)]
        public void Probe(int truePlay)
        {
            Bass.DeviceBufferLength = 10;
            Bass.UpdatePeriod = 5;
            Bass.PlaybackBufferLength = 100;
            Bass.DeviceNonStop = true;
            Bass.Configure(Configuration.TruePlayPosition, truePlay);

            Assert.That(Bass.Init(-1, 44100, DeviceInitFlags.Latency), Is.True, $"init: {Bass.LastError}");

            try
            {
                Bass.GetInfo(out var info);
                TestContext.Out.WriteLine($"device rate {info.SampleRate} Hz, BASS latency {info.Latency} ms, min buffer {info.MinBufferLength} ms, true play {truePlay}");

                int stream = Bass.CreateStream(44100, 2, BassFlags.Float, (handle, buffer, length, user) =>
                {
                    unsafe
                    {
                        new Span<byte>((void*)buffer, length).Clear();
                    }

                    return length;
                });
                Assert.That(stream, Is.Not.Zero, $"stream: {Bass.LastError}");
                Bass.ChannelSetAttribute(stream, ChannelAttribute.Volume, 0);
                Bass.ChannelSetAttribute(stream, ChannelAttribute.Buffer, 0);
                Assert.That(Bass.ChannelPlay(stream), Is.True);

                var samples = new List<(long T, long Pos)>();
                long end = Clock.Now + 3_000_000_000;

                while (Clock.Now < end)
                {
                    long t0 = Clock.Now;
                    long pos = Bass.ChannelGetPosition(stream);
                    long t1 = Clock.Now;

                    if (t1 - t0 < 20_000 && pos >= 0)
                        samples.Add(((t0 + t1) / 2, pos / 8)); // float stereo: 8 bytes per frame
                }

                Bass.StreamFree(stream);
                report(samples);
            }
            finally
            {
                Bass.Free();
            }
        }

        private static void report(List<(long T, long Pos)> samples)
        {
            // Points where the position changed: the earliest read after each change.
            var changes = new List<(long T, long Pos)>();
            for (int i = 1; i < samples.Count; i++)
            {
                if (samples[i].Pos != samples[i - 1].Pos)
                    changes.Add(samples[i]);
            }

            var steps = changes.Zip(changes.Skip(1), (a, b) => (dt: (b.T - a.T) / 1e6, dpos: b.Pos - a.Pos)).ToList();
            TestContext.Out.WriteLine($"{samples.Count} reads, {changes.Count} position changes");
            TestContext.Out.WriteLine("step sizes (frames): " + string.Join(", ", steps.GroupBy(s => s.dpos).OrderByDescending(g => g.Count()).Take(6).Select(g => $"{g.Key}×{g.Count()}")));
            TestContext.Out.WriteLine($"time between changes: median {median(steps.Select(s => s.dt)):0.000} ms, max {steps.Max(s => s.dt):0.000} ms");

            // Least squares of time against position over change points.
            double mx = changes.Average(c => (double)c.Pos), my = changes.Average(c => (double)c.T);
            double sxy = changes.Sum(c => (c.Pos - mx) * (c.T - my)), sxx = changes.Sum(c => (c.Pos - mx) * (c.Pos - mx));
            double slope = sxy / sxx; // ns per frame
            var residuals = changes.Select(c => (c.T - (my + slope * (c.Pos - mx))) / 1e6).ToList();

            TestContext.Out.WriteLine($"effective rate {1e9 / slope:0.000} Hz ({(1e9 / slope / 44100 - 1) * 1e6:0.0} ppm vs nominal)");
            TestContext.Out.WriteLine($"residuals: sd {Math.Sqrt(residuals.Average(r => r * r)):0.000} ms, min {residuals.Min():0.000} ms, max {residuals.Max():0.000} ms");
        }

        private static double median(IEnumerable<double> values)
        {
            var sorted = values.OrderBy(v => v).ToList();
            return sorted[sorted.Count / 2];
        }
    }
}
