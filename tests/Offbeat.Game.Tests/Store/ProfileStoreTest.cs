using System;
using System.Linq;
using NUnit.Framework;
using Offbeat.Core.Scoring;
using Offbeat.Game.Store;

namespace Offbeat.Game.Tests.Store
{
    [TestFixture]
    public sealed class ProfileStoreTest : IDisposable
    {
        private static readonly AudioDeviceIdentity headphones = new AudioDeviceIdentity("{0.0.0.00000000}.{aaaa}", "Headphones");
        private static readonly AudioDeviceIdentity speakers = new AudioDeviceIdentity("{0.0.0.00000000}.{bbbb}", "Speakers");

        private TempDatabase temp = null!;
        private ProfileStore store = null!;

        [SetUp]
        public void SetUp()
        {
            temp = new TempDatabase();
            store = new ProfileStore(temp.Database);
        }

        [TearDown]
        public void Dispose() => temp?.Dispose();

        [Test]
        public void TestFirstUseCreatesTheDefaultProfile()
        {
            Assert.That(store.Profiles(), Is.Empty);

            var current = store.Current();

            Assert.That(current.Name, Is.EqualTo(ProfileStore.DEFAULT_PROFILE_NAME));
            Assert.That(store.Profiles().Single(), Is.EqualTo(current));
            Assert.That(store.Current(), Is.EqualTo(current), "not created twice");
        }

        [Test]
        public void TestCurrentIsRemembered()
        {
            store.Current();
            var laptop = store.Create("Laptop");
            store.SetCurrent(laptop);

            Assert.That(new ProfileStore(temp.Database).Current(), Is.EqualTo(laptop));
        }

        [Test]
        public void TestNamesAreTrimmedAndUniqueIgnoringCase()
        {
            var desk = store.Create("  Desk  ");
            Assert.That(desk.Name, Is.EqualTo("Desk"));

            var e = Assert.Throws<ArgumentException>(() => store.Create("desk"))!;
            Assert.That(e.Message, Does.Contain("already a profile"));
            Assert.Throws<ArgumentException>(() => store.Create("   "));
            Assert.That(store.Profiles(), Has.Count.EqualTo(1));
        }

        [Test]
        public void TestSavedResultRoundTrips()
        {
            var profile = store.Current();
            var session = TempDatabase.Finished(OffsetTestMode.Audio, meanMs: 20);

            var saved = store.Save(profile, session, headphones);
            var loaded = store.LatestAudioResult(profile);

            Assert.That(loaded, Is.Not.Null);
            Assert.Multiple(() =>
            {
                Assert.That(loaded!.Id, Is.EqualTo(saved.Id));
                Assert.That(loaded.ProfileId, Is.EqualTo(profile.Id));
                Assert.That(loaded.CreatedAt, Is.EqualTo(saved.CreatedAt));
                Assert.That(loaded.Mode, Is.EqualTo(OffsetTestMode.Audio));
                Assert.That(loaded.Bpm, Is.EqualTo(120));
                Assert.That(loaded.MeanNanos, Is.EqualTo(session.Analysis.Stats.MeanNanos));
                Assert.That(loaded.MeanNanos / 1e6, Is.EqualTo(20).Within(1));
                Assert.That(loaded.UnstableRate, Is.EqualTo(session.Analysis.Stats.UnstableRate));
                Assert.That(loaded.TapsUsed, Is.EqualTo(session.Analysis.Used.Count));
                Assert.That(loaded.TapsCounted, Is.EqualTo(session.Counted));
                Assert.That(loaded.Settled, Is.EqualTo(session.Analysis.Settled));
                Assert.That(loaded.RecommendedStable, Is.EqualTo(OffsetRecommendation.For(OsuClient.Stable, session.Analysis.Stats.MeanNanos)));
                Assert.That(loaded.RecommendedLazer, Is.EqualTo(OffsetRecommendation.For(OsuClient.Lazer, session.Analysis.Stats.MeanNanos)));
                Assert.That(loaded.Device, Is.EqualTo(headphones));
            });
        }

        [Test]
        public void TestResultsAreKeptPerProfile()
        {
            var desk = store.Current();
            var laptop = store.Create("Laptop");

            store.Save(desk, TempDatabase.Finished(OffsetTestMode.Audio, 20), headphones);

            Assert.That(store.LatestAudioResult(desk), Is.Not.Null);
            Assert.That(store.LatestAudioResult(laptop), Is.Null);
        }

        [Test]
        public void TestLatestAudioResultIgnoresDiagnostics()
        {
            var profile = store.Current();
            var audio = store.Save(profile, TempDatabase.Finished(OffsetTestMode.Audio, 20), headphones);
            store.Save(profile, TempDatabase.Finished(OffsetTestMode.Visual, 60), headphones);

            Assert.That(store.LatestAudioResult(profile)!.Id, Is.EqualTo(audio.Id));

            var newer = store.Save(profile, TempDatabase.Finished(OffsetTestMode.Audio, 10), speakers);
            Assert.That(store.LatestAudioResult(profile)!.Id, Is.EqualTo(newer.Id), "same millisecond: the later row wins");
        }

        [Test]
        public void TestResultsListsEveryModeOldestFirst()
        {
            var desk = store.Current();
            var laptop = store.Create("Laptop");
            var first = store.Save(desk, TempDatabase.Finished(OffsetTestMode.Audio, 20), null);
            var second = store.Save(desk, TempDatabase.Finished(OffsetTestMode.Visual, 50), null);
            var other = store.Save(laptop, TempDatabase.Finished(OffsetTestMode.Audio, 10), null);

            Assert.That(store.Results(desk).Select(r => r.Id), Is.EqualTo(new[] { first.Id, second.Id }));
            Assert.That(store.Results().Select(r => r.Id), Is.EqualTo(new[] { first.Id, second.Id, other.Id }));
        }

        [Test]
        public void TestUnknownDeviceIsStored()
        {
            var profile = store.Current();
            store.Save(profile, TempDatabase.Finished(OffsetTestMode.Audio, 20), null);
            Assert.That(store.LatestAudioResult(profile)!.Device, Is.Null);

            store.Save(profile, TempDatabase.Finished(OffsetTestMode.Audio, 20), new AudioDeviceIdentity(null, "Speakers"));
            Assert.That(store.LatestAudioResult(profile)!.Device, Is.EqualTo(new AudioDeviceIdentity(null, "Speakers")));
        }

        [Test]
        public void TestPreferredKeys()
        {
            var desk = store.Current();
            var laptop = store.Create("Laptop");
            Assert.That(store.PreferredKeys(desk), Is.Empty);

            store.SetPreferredKeys(desk, new ushort[] { 0x5A, 0x58, 0x5A, 0 }); // Z, X, a duplicate, and nothing

            Assert.That(store.PreferredKeys(desk), Is.EqualTo(new ushort[] { 0x5A, 0x58 }));
            Assert.That(store.PreferredKeys(laptop), Is.Empty);
        }

        [Test]
        public void TestDeletingAProfileDeletesItsResults()
        {
            var profile = store.Current();
            store.Save(profile, TempDatabase.Finished(OffsetTestMode.Audio, 20), headphones);

            long remaining = temp.Database.Use(c =>
            {
                using var command = c.CreateCommand();
                command.CommandText = "DELETE FROM hardware_profiles";
                command.ExecuteNonQuery();
                command.CommandText = "SELECT COUNT(*) FROM offset_results";
                return (long)command.ExecuteScalar()!;
            });

            Assert.That(remaining, Is.Zero);
        }

        [TestCase("{a}", "Headphones", "{a}", "Headphones", false)]
        [TestCase("{a}", "Headphones", "{A}", "Renamed", false)] // same endpoint, renamed: no
        [TestCase("{a}", "Headphones", "{b}", "Headphones", true)] // two identical models: the ID tells them apart
        [TestCase(null, "Headphones", "{b}", "Headphones", false)] // no ID on one side: names
        [TestCase(null, "Headphones", "{b}", "Speakers", true)]
        public void TestNeedsRetest(string? oldId, string oldName, string? newId, string newName, bool expected)
        {
            var latest = new OffsetResult(1, 1, DateTimeOffset.UnixEpoch, OffsetTestMode.Audio, 120, 0, 0, 0, 0, 0, 48, 50, true, -15, -15,
                new AudioDeviceIdentity(oldId, oldName));

            Assert.That(ProfileStore.NeedsRetest(latest, new AudioDeviceIdentity(newId, newName)), Is.EqualTo(expected));
        }

        [Test]
        public void TestNoRetestWithoutBothDevices()
        {
            Assert.That(ProfileStore.NeedsRetest(null, speakers), Is.False);
            Assert.That(ProfileStore.NeedsRetest(new OffsetResult(1, 1, DateTimeOffset.UnixEpoch, OffsetTestMode.Audio, 120, 0, 0, 0, 0, 0, 48, 50,
                true, -15, -15, headphones), null), Is.False);
        }

        [Test]
        public void TestUnavailableOnAnOldDatabase()
        {
            using var old = new TempDatabase(path => LocalDatabase.Open(path, Migrations.ALL[..1]));
            var oldStore = new ProfileStore(old.Database);

            Assert.That(oldStore.IsAvailable, Is.False);
            Assert.That(oldStore.Profiles(), Is.Empty);
            Assert.Throws<InvalidOperationException>(() => oldStore.Current());
        }
    }
}
