using System.IO;
using System.IO.Compression;
using System.Linq;
using NUnit.Framework;
using Offbeat.Core.Drills;
using Offbeat.Core.Input;
using Offbeat.Game.Audio;
using Offbeat.Game.Input;
using Offbeat.Game.Maps;
using Offbeat.Game.Screens;
using osu.Framework.Graphics;
using osu.Framework.Screens;
using osu.Framework.Testing;

namespace Offbeat.Game.Tests.Visual
{
    /// <summary>Choosing a map's stream: searching a Songs folder, opening a .osz, and playing a section.</summary>
    [TestFixture]
    public partial class TestSceneMapPicker : OffbeatTestScene
    {
        private string folder = null!;
        private MapPicker picker = null!;
        private MapSectionDrill? chosen;

        /// <summary>A 200 BPM map with one 16-note stream at 2 s.</summary>
        private static string beatmap(string version) =>
            "osu file format v14\n[General]\nMode: 0\n[Metadata]\nTitle:Song\nArtist:Artist\nCreator:mapper\nVersion:" + version
            + "\n[TimingPoints]\n1000,300,4,2,0,60,1,0\n[HitObjects]\n"
            + string.Join("\n", Enumerable.Range(0, 16).Select(i => $"256,192,{2000 + i * 75},1,0,0:0:0:0:"));

        [SetUpSteps]
        public void SetUpSteps()
        {
            AddStep("a songs folder", () =>
            {
                folder = Path.Combine(Path.GetTempPath(), "offbeat-songs-" + Path.GetRandomFileName());
                string set = Directory.CreateDirectory(Path.Combine(folder, "123 Artist - Song")).FullName;
                File.WriteAllText(Path.Combine(set, "Artist - Song (mapper) [Insane].osu"), beatmap("Insane"));
                File.WriteAllText(Path.Combine(set, "Artist - Song (mapper) [Easy].osu"), beatmap("Easy"));

                chosen = null;
                Child = picker = new MapPicker(folder);
                picker.Chosen += s => chosen = s;
            });
        }

        [Test]
        public void TestSearchAndChoose()
        {
            AddStep("search", () => picker.Search("artist insane"));
            AddUntilStep("found the difficulty", () => picker.Listed.SequenceEqual(new[] { "Artist - Song (mapper) [Insane]" }));
            AddStep("open it", () => picker.Open(Directory.GetFiles(folder, "*Insane*.osu", SearchOption.AllDirectories)[0]));
            AddUntilStep("its stream", () => picker.Listed.SequenceEqual(new[] { "0:02 · 16 notes · 200 BPM · the hardest" }));
            AddStep("choose it", () => picker.ChildrenOfType<Graphics.ListRow>().Single().TriggerClick());
            AddAssert("a drill of it", () => chosen is { Bpm: 200, Ticks.Length: 16 } d && d.Title == "Artist - Song [Insane] · 0:02");
        }

        [Test]
        public void TestNothingMatches()
        {
            AddStep("search", () => picker.Search("nothing like this"));
            AddUntilStep("says so", () => picker.ChildrenOfType<Graphics.Notice>().Any(n => n.Text.Contains("Nothing in your songs matches")));
        }

        [Test]
        public void TestOpensAMapset()
        {
            string osz = null!;
            AddStep("open a .osz", () =>
            {
                osz = Path.Combine(folder, "set.osz");
                using (var zip = ZipFile.Open(osz, ZipArchiveMode.Create))
                {
                    foreach (string version in new[] { "Hard", "Insane" })
                    {
                        using var writer = new StreamWriter(zip.CreateEntry($"Artist - Song (mapper) [{version}].osu").Open());
                        writer.Write(beatmap(version));
                    }
                }

                picker.Open(osz);
            });
            AddUntilStep("its difficulties", () => picker.Listed.SequenceEqual(new[] { "Artist - Song [Hard]", "Artist - Song [Insane]" }));
        }

        [Test]
        public void TestRefusesOtherFiles()
        {
            AddStep("open a text file", () =>
            {
                string path = Path.Combine(folder, "notes.osu");
                File.WriteAllText(path, "hello");
                picker.Open(path);
            });
            AddUntilStep("says why", () => picker.ChildrenOfType<Graphics.Notice>().Any(n => n.Text.Contains("isn't an osu! beatmap")));
        }

        [Test]
        public void TestDrillsScreenShowsItForMaps()
        {
            DrillsScreen screen = null!;
            AddStep("drills", () =>
            {
                Child = new TestDependencies(
                    (typeof(TimedInputPump), new TimedInputPump(NullTimedInputSource.INSTANCE)),
                    (typeof(MetronomeHost), new MetronomeHost()))
                {
                    RelativeSizeAxes = Axes.Both,
                    Child = new ScreenStack(screen = new DrillsScreen()) { RelativeSizeAxes = Axes.Both },
                };
            });
            AddUntilStep("loaded", () => screen.IsLoaded);
            AddAssert("hidden for a stream", () => !screen.MapPicker.Parent!.IsPresent);
            AddStep("choose Map", () => screen.Editor.Load(new MapSectionDrill()));
            AddAssert("shown", () => screen.MapPicker.Parent!.IsPresent);
            AddStep("a section chosen", () => screen.Editor.Load(new MapSectionDrill { Title = "Artist - Song [Insane] · 0:02", Bpm = 200, SourceBpm = 200, Ticks = [0, 12, 24, 36] }));
            AddAssert("ready to start", () => screen.Editor.Problem == null);
        }

        protected override void Dispose(bool isDisposing)
        {
            base.Dispose(isDisposing);
            if (folder != null && Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
        }
    }
}
