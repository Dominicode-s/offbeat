using System;
using NUnit.Framework;
using Offbeat.Core.Drills;
using Offbeat.Core.Scoring;
using Offbeat.Game.Store;
using Offbeat.Game.Tests.Store;

namespace Offbeat.Game.Tests
{
    /// <summary>
    /// Writes a database of made-up history, for screenshots and trying the Progress screen: run it explicitly with
    /// OFFBEAT_DEMO_DB set to the file to write (e.g. next to Offbeat.exe, then start it with --portable).
    /// </summary>
    [TestFixture]
    [Explicit("Writes a demo database; run by hand.")]
    public class DemoData
    {
        [Test]
        public void WriteDemoDatabase()
        {
            string? path = Environment.GetEnvironmentVariable("OFFBEAT_DEMO_DB");
            if (string.IsNullOrEmpty(path))
                Assert.Ignore("Set OFFBEAT_DEMO_DB to the database file to write.");

            using var database = LocalDatabase.Open(path);
            var profiles = new ProfileStore(database);
            var runs = new RunStore(database);
            var random = new DrillRandom(7);

            // Timing slowly tightening over three weeks of streams, with some days worse than others.
            for (int day = 0; day < 21; day++)
            {
                int wobble = Math.Max(4, 22 - day / 2 + random.NextInt(-4, 4));
                runs.Save(RunStoreTest.Played(new StreamDrill { Seed = (ulong)day, Bpm = 180, Notes = 128 }, errorMs: wobble), profiles.Current());
            }

            for (int i = 0; i < 5; i++)
                profiles.Save(profiles.Current(), TempDatabase.Finished(OffsetTestMode.Audio, 18 + random.NextInt(-3, 3)), new AudioDeviceIdentity("{demo}", "Headphones"));

            Assert.That(runs.All(), Has.Count.EqualTo(21));
            Assert.That(profiles.Results(), Has.Count.EqualTo(5));
        }
    }
}
