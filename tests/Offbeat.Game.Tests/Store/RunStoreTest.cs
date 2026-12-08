using System;
using System.Linq;
using NUnit.Framework;
using Offbeat.Core.Drills;
using Offbeat.Game.Store;

namespace Offbeat.Game.Tests.Store
{
    [TestFixture]
    public sealed class RunStoreTest : IDisposable
    {
        private const long ms = 1_000_000;

        private TempDatabase temp = null!;
        private RunStore runs = null!;

        [SetUp]
        public void SetUp()
        {
            temp = new TempDatabase();
            runs = new RunStore(temp.Database);
        }

        [TearDown]
        public void Dispose() => temp?.Dispose();

        /// <summary>A stream run with every note <paramref name="errorMs"/> off, alternately early and late, the first <paramref name="missed"/> missed.</summary>
        public static DrillRun Played(DrillSpec spec, double od = 8, int errorMs = 5, int missed = 0, bool completed = true)
        {
            var chart = spec.Generate();
            var taps = chart.Notes.Where(n => n.Index >= missed).Select(n => new DrillTap(n.TimeNanos + (n.Index % 2 == 0 ? errorMs : -errorMs) * ms, (TapKey)(n.Index % 2)));
            return new DrillRun(spec, od, new[] { new DrillSetRun(0, chart, DrillJudge.Replay(chart, new HitWindows(od), taps)) }, completed);
        }

        private static StreamDrill stream(ulong seed = 1) => new StreamDrill { Seed = seed, Bpm = 120, Notes = 32 };

        [Test]
        public void TestSavedRunsAreListedNewestFirst()
        {
            var first = runs.Save(Played(stream()), null);
            var second = runs.Save(Played(new RhythmDrill { Seed = 4, Bpm = 120, Beats = 16 }), null);

            var recent = runs.Recent(10);
            Assert.That(recent.Select(r => r.Id), Is.EqualTo(new[] { second.Id, first.Id }));
            Assert.That(recent[1].Spec, Is.EqualTo(stream()));
            Assert.That(recent[1].Summary, Is.EqualTo(DrillSummary.Of(Played(stream()))));
            Assert.That(runs.Recent(1), Has.Count.EqualTo(1));
        }

        [Test]
        public void TestLoadRescoresTheSameRun()
        {
            var run = Played(new BurstDrill { Seed = 9, Bpm = 180, BurstSize = 5, SizeVariation = 2, Bursts = 8 }, errorMs: 12, missed: 3);
            var stored = runs.Save(run, null);
            var loaded = runs.Load(stored.Id)!;

            Assert.That(loaded.Spec, Is.EqualTo(run.Spec));
            Assert.That(loaded.Sets[0].Judge.Judgements, Is.EqualTo(run.Sets[0].Judge.Judgements));
            Assert.That(DrillSummary.Of(loaded), Is.EqualTo(stored.Summary));
            Assert.That(runs.Load(stored.Id + 100), Is.Null);
        }

        [Test]
        public void TestPersonalBestIsPerDrillAndOd()
        {
            runs.Save(Played(stream(), errorMs: 30), null); // 100s at OD 8
            var best = runs.Save(Played(stream(seed: 2), errorMs: 5), null); // another seed: the same drill
            runs.Save(Played(stream(), od: 5, errorMs: 1), null); // other OD
            runs.Save(Played(new StreamDrill { Seed = 1, Bpm = 130, Notes = 32 }, errorMs: 0), null); // other drill

            Assert.That(runs.PersonalBest(stream(seed: 77), 8)!.Id, Is.EqualTo(best.Id));
            Assert.That(runs.PersonalBest(stream(), 5)!.Summary.UnstableRate, Is.EqualTo(10).Within(1e-9));
            Assert.That(runs.PersonalBest(stream(), 9), Is.Null);
        }

        [Test]
        public void TestStoppedRunsAndExclusions()
        {
            var finished = runs.Save(Played(stream(), errorMs: 30), null);
            runs.Save(Played(stream(), errorMs: 0, completed: false), null);

            Assert.That(runs.PersonalBest(stream(), 8)!.Id, Is.EqualTo(finished.Id), "a stopped run is never a best");
            Assert.That(runs.PersonalBest(stream(), 8, before: finished.Id), Is.Null);
        }

        [Test]
        public void TestBestAtTheTime()
        {
            var first = runs.Save(Played(stream(), errorMs: 30), null);
            var second = runs.Save(Played(stream(), errorMs: 5), null);
            runs.Save(Played(stream(), errorMs: 0), null); // later and better

            Assert.That(runs.PersonalBest(stream(), 8, before: second.Id)!.Id, Is.EqualTo(first.Id), "what the second run had to beat");
        }

        [Test]
        public void TestTiesKeepTheEarlierBest()
        {
            var first = runs.Save(Played(stream()), null);
            runs.Save(Played(stream()), null);
            Assert.That(runs.PersonalBest(stream(), 8)!.Id, Is.EqualTo(first.Id));
        }

        [Test]
        public void TestUnreadableRowsAreSkipped()
        {
            runs.Save(Played(stream()), null);
            temp.Database.Use(c =>
            {
                using var command = c.CreateCommand();
                command.CommandText = "UPDATE drill_runs SET spec = '{\"kind\":\"teleport\"}'";
                return command.ExecuteNonQuery();
            });

            Assert.That(runs.Recent(10), Is.Empty);
            Assert.That(runs.PersonalBest(stream(), 8), Is.Null);
        }

        [Test]
        public void TestProfileLinkSurvivesDeletingTheProfile()
        {
            var profiles = new ProfileStore(temp.Database);
            var profile = profiles.Current();
            var stored = runs.Save(Played(stream()), profile);
            Assert.That(runs.Recent(1)[0].ProfileId, Is.EqualTo(profile.Id));

            temp.Database.Use(c =>
            {
                using var command = c.CreateCommand();
                command.CommandText = "DELETE FROM hardware_profiles";
                return command.ExecuteNonQuery();
            });

            Assert.That(runs.Recent(1)[0].Id, Is.EqualTo(stored.Id), "the run stays");
            Assert.That(runs.Recent(1)[0].ProfileId, Is.Null);
        }

        [Test]
        public void TestHistoryAndDrillsPlayed()
        {
            var a = runs.Save(Played(stream(1), errorMs: 30), null);
            runs.Save(Played(stream(2), errorMs: 10, completed: false), null);
            var c = runs.Save(Played(stream(3), od: 5), null);
            runs.Save(Played(new SingleTapDrill { Bpm = 120, Notes = 32 }), null);

            Assert.That(runs.History(stream(9)).Select(r => r.Id), Is.EqualTo(new[] { a.Id, c.Id }), "finished runs, any seed and OD, oldest first");
            Assert.That(runs.Drills().Select(d => (d.Spec.GetType(), d.Runs)), Is.EqualTo(new[] { (typeof(SingleTapDrill), 1), (typeof(StreamDrill), 2) }));
            Assert.That(runs.Drills()[1].Spec, Is.EqualTo(stream(0)), "without a seed");
            Assert.That(runs.All(), Has.Count.EqualTo(4));
        }

        [Test]
        public void TestDrillKeyIgnoresTheSeedOnly()
        {
            Assert.That(RunStore.DrillKey(stream(1)), Is.EqualTo(RunStore.DrillKey(stream(2))));
            Assert.That(RunStore.DrillKey(stream()), Is.Not.EqualTo(RunStore.DrillKey(stream() with { Notes = 33 })));
        }

        [Test]
        public void TestUnavailableOnAnOldDatabase()
        {
            using var old = new TempDatabase(path => LocalDatabase.Open(path, Migrations.ALL[..2]));
            var oldRuns = new RunStore(old.Database);

            Assert.That(oldRuns.IsAvailable, Is.False);
            Assert.That(oldRuns.Recent(5), Is.Empty);
            Assert.That(oldRuns.PersonalBest(stream(), 8), Is.Null);
            Assert.Throws<InvalidOperationException>(() => oldRuns.Save(Played(stream()), null));
        }
    }
}
