using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using Offbeat.Core.Drills;
using Offbeat.Core.Scoring;
using Offbeat.Game.Progress;
using Offbeat.Game.Store;

namespace Offbeat.Game.Tests.Progress
{
    [TestFixture]
    public class CsvExportTest
    {
        private static readonly DateTimeOffset at = new DateTimeOffset(2026, 12, 7, 21, 30, 5, TimeSpan.FromHours(1));

        [Test]
        public void TestRuns()
        {
            var summary = new DrillSummary(0.987654321, 92.5, -3.25, 120, 110, 15, 2, 1, 130, 0, 0, true, 3, 1, 0, 0.95);
            var run = new StoredRun(1, at, new StreamDrill { Bpm = 180, Notes = 128 }, 8, summary, 7);
            string csv = CsvExport.Runs(new[] { run }, new Dictionary<long, string> { [7] = "Desk, \"main\"" });
            string[] lines = csv.Split("\r\n");

            Assert.That(lines[0], Does.StartWith("played_at,drill,drill_type,spec,od,completed,accuracy,keyed_accuracy,unstable_rate"));
            Assert.That(lines[1], Does.StartWith("2026-12-07T20:30:05Z,Stream · 180 BPM · 128 notes · alternate,Stream,\"{\"\"kind\"\":\"\"stream\"\""));
            Assert.That(lines[1], Does.Contain(",8,1,0.987654,0.95,92.5,-3.25,120,110,15,2,1,3,1,130,0,0,"));
            Assert.That(lines[1], Does.EndWith(",\"Desk, \"\"main\"\"\""), "quoted, quotes doubled");
            Assert.That(lines[2], Is.Empty, "ends with a newline");
        }

        [Test]
        public void TestFormulasAreDefused()
        {
            var run = new StoredRun(1, at, new StreamDrill(), 8, new DrillSummary(1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, true), 7);
            string csv = CsvExport.Runs(new[] { run }, new Dictionary<long, string> { [7] = "=HYPERLINK(\"x\")" });
            Assert.That(csv, Does.Contain(",\"'=HYPERLINK(\"\"x\"\")\""));
            Assert.That(csv, Does.Not.Contain(",=HYPERLINK"));
        }

        [Test]
        public void TestOffsets()
        {
            var result = new OffsetResult(1, 7, at, OffsetTestMode.Audio, 120, 23_456_789, 23_000_000, 9_000_000, 90, double.PositiveInfinity, 48, 50, true,
                -38, -38, new AudioDeviceIdentity("{a}", "Headphones"));
            string[] lines = CsvExport.Offsets(new[] { result }, new Dictionary<long, string> { [7] = "My setup" }).Split("\r\n");

            Assert.That(lines[0], Is.EqualTo("tested_at,profile,mode,bpm,mean_error_ms,median_error_ms,sd_ms,unstable_rate,ci95_halfwidth_ms,"
                                             + "taps_used,taps_counted,settled,recommended_stable,recommended_lazer,audio_device"));
            Assert.That(lines[1], Is.EqualTo("2026-12-07T20:30:05Z,My setup,Audio,120,23.456789,23,9,90,,48,50,1,-38,-38,Headphones"));
        }

        [Test]
        public void TestWritesADatedFileWithABom()
        {
            string folder = Path.Combine(Path.GetTempPath(), "offbeat-tests", Guid.NewGuid().ToString("N"));
            try
            {
                string path = CsvExport.Write(folder, "offbeat-runs", "a,b\r\n", at);
                Assert.That(Path.GetFileName(path), Does.Match(@"^offbeat-runs-2026-12-07-\d{6}\.csv$"));
                Assert.That(File.ReadAllBytes(path)[..3], Is.EqualTo(new byte[] { 0xEF, 0xBB, 0xBF }));

                string again = CsvExport.Write(folder, "offbeat-runs", "c,d\r\n", at);
                Assert.That(again, Is.Not.EqualTo(path), "same second: a new file");
                Assert.That(Path.GetFileName(again), Does.EndWith("-2.csv"));
                Assert.That(File.ReadAllText(path), Does.Contain("a,b"), "the first isn't overwritten");
            }
            finally
            {
                if (Directory.Exists(folder))
                    Directory.Delete(folder, true);
            }
        }
    }
}
