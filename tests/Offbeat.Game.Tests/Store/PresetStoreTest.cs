using System;
using NUnit.Framework;
using Offbeat.Core.Drills;
using Offbeat.Game.Store;

namespace Offbeat.Game.Tests.Store
{
    [TestFixture]
    public sealed class PresetStoreTest : IDisposable
    {
        private TempDatabase temp = null!;
        private PresetStore presets = null!;

        [SetUp]
        public void SetUp()
        {
            temp = new TempDatabase();
            presets = new PresetStore(temp.Database);
        }

        [TearDown]
        public void Dispose() => temp?.Dispose();

        [Test]
        public void TestSaveListDelete()
        {
            var a = presets.Save(" Morning ", new StreamDrill { Seed = 99, Bpm = 190, Notes = 64 });
            var b = presets.Save("Bursts", new BurstDrill { Bpm = 210 });

            Assert.That(a.Name, Is.EqualTo("Morning"));
            Assert.That(a.Spec.Seed, Is.Zero, "the seed isn't kept");
            Assert.That(presets.All(), Is.EqualTo(new[] { a, b }));

            presets.Delete(a);
            Assert.That(presets.All(), Is.EqualTo(new[] { b }));
        }

        [Test]
        public void TestNamesAndSpecsAreChecked()
        {
            presets.Save("Mine", new StreamDrill());

            Assert.That(Assert.Throws<ArgumentException>(() => presets.Save("MINE", new StreamDrill()))!.Message, Does.Contain("already a preset"));
            Assert.Throws<ArgumentException>(() => presets.Save("  ", new StreamDrill()));
            Assert.Throws<ArgumentException>(() => presets.Save(new string('x', PresetStore.MAX_NAME_LENGTH + 1), new StreamDrill()));
            Assert.Throws<ArgumentException>(() => presets.Save("Too long", new DeathstreamDrill { StartBpm = 400, EndBpm = 400, Seconds = 600 }));
            Assert.That(presets.All(), Has.Count.EqualTo(1));
        }

        [Test]
        public void TestUnreadableRowsAreSkipped()
        {
            presets.Save("Mine", new StreamDrill());
            temp.Database.Use(c =>
            {
                using var command = c.CreateCommand();
                command.CommandText = "UPDATE drill_presets SET spec = '{}'";
                return command.ExecuteNonQuery();
            });

            Assert.That(presets.All(), Is.Empty);
        }

        [Test]
        public void TestUnavailableOnAnOldDatabase()
        {
            using var old = new TempDatabase(path => LocalDatabase.Open(path, Migrations.ALL[..3]));
            var oldPresets = new PresetStore(old.Database);

            Assert.That(oldPresets.All(), Is.Empty);
            Assert.Throws<InvalidOperationException>(() => oldPresets.Save("Mine", new StreamDrill()));
            Assert.That(new RunStore(old.Database).IsAvailable, Is.False, "runs need v4 for the offset column");
        }
    }
}
