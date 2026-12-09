using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Offbeat.Core.Drills;
using Offbeat.Core.Maps;
using Offbeat.Game.Graphics;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Graphics.Sprites;

namespace Offbeat.Game.Maps
{
    /// <summary>
    /// Choosing a map's section to play: search osu!(stable)'s songs (or open a dropped .osu/.osz), pick a difficulty, then
    /// one of its streams. Reading files happens off the update thread.
    /// </summary>
    public partial class MapPicker : CompositeDrawable
    {
        private const double search_delay_ms = 250;

        private readonly string? songsFolder;
        private readonly OffbeatTextBox search;
        private readonly FillFlowContainer files, difficulties, sections;
        private readonly SpriteText heading;
        private readonly Notice message;
        private int searchRun, openRun; // the latest of each: older results are dropped
        private CancellationTokenSource? searching;

        /// <summary>Raised when the player picks a section.</summary>
        public event Action<MapSectionDrill>? Chosen;

        /// <param name="songsFolder">osu!(stable)'s Songs folder, or null if it isn't there.</param>
        public MapPicker(string? songsFolder)
        {
            this.songsFolder = songsFolder;
            Width = Paragraph.MEASURE;
            AutoSizeAxes = Axes.Y;

            InternalChild = new FillFlowContainer
            {
                RelativeSizeAxes = Axes.X,
                AutoSizeAxes = Axes.Y,
                Direction = FillDirection.Vertical,
                Spacing = new osuTK.Vector2(0, 12),
                Children = new Drawable[]
                {
                    search = new OffbeatTextBox { Width = 360, PlaceholderText = "Search your osu! songs", Alpha = songsFolder == null ? 0 : 1 },
                    new Paragraph
                    {
                        Text = (songsFolder == null ? "osu!(stable)'s Songs folder wasn't found. " : string.Empty)
                               + "You can also drop a .osu or .osz file on this window; from osu!(lazer), export the beatmap first.",
                    },
                    message = new Notice(OffbeatColours.HIT_50),
                    files = list(),
                    heading = new SpriteText { Font = OffbeatFont.Sans(OffbeatFont.LEAD, FontWeight.Medium), Colour = OffbeatColours.PAPER, Truncate = true, MaxWidth = Paragraph.MEASURE },
                    difficulties = list(),
                    sections = list(),
                },
            };

            search.Current.BindValueChanged(e => scheduleSearch(e.NewValue));
        }

        /// <summary>The search results, the difficulties, and the sections, as listed (for tests).</summary>
        public IReadOnlyList<string> Listed
        {
            get
            {
                var all = new List<string>();
                foreach (var flow in new[] { files, difficulties, sections })
                {
                    foreach (var child in flow)
                    {
                        if (child is ListRow row)
                            all.Add(row.Text);
                    }
                }

                return all;
            }
        }

        /// <summary>Searches the Songs folder for <paramref name="query"/> straight away (the box waits for typing to settle).</summary>
        public Task Search(string query)
        {
            int run = ++searchRun;
            searching?.Cancel();
            files.Clear();
            message.Text = string.Empty;
            if (songsFolder == null || string.IsNullOrWhiteSpace(query))
                return Task.CompletedTask;

            var cancellation = (searching = new CancellationTokenSource()).Token;
            return Task.Run(() => MapLibrary.Search(songsFolder, query, cancellation: cancellation), cancellation).ContinueWith(t => Schedule(() =>
            {
                if (run != searchRun || t.IsCanceled)
                    return;
                if (t.IsFaulted || t.Result.Count == 0)
                {
                    message.Text = t.IsFaulted ? "Couldn't search the Songs folder." : $"Nothing in your songs matches \"{query.Trim()}\".";
                    return;
                }

                foreach (var file in t.Result)
                {
                    var chosen = file;
                    files.Add(new ListRow(file.Name, () => _ = Open(chosen.Path)));
                }
            }), TaskScheduler.Default);
        }

        /// <summary>Opens a .osu or .osz and lists what's in it.</summary>
        public Task Open(string path)
        {
            int run = ++openRun;
            clear();
            heading.Text = "Reading…";

            return Task.Run(() => MapLibrary.Open(path)).ContinueWith(t => Schedule(() =>
            {
                if (run != openRun)
                    return;
                heading.Text = string.Empty;

                if (t.IsFaulted)
                {
                    message.Text = t.Exception?.InnerException is FormatException f ? f.Message : "Couldn't read that beatmap.";
                    return;
                }

                files.Clear(); // a map's open: the search results have done their job
                var maps = t.Result;
                if (maps.Count == 1)
                {
                    showSections(maps[0].Map);
                    return;
                }

                heading.Text = "Choose a difficulty";
                foreach (var (name, map) in maps)
                {
                    var chosen = map;
                    difficulties.Add(new ListRow(name, () => showSections(chosen)));
                }
            }), TaskScheduler.Default);
        }

        private void showSections(OsuBeatmap map)
        {
            difficulties.Clear();
            sections.Clear();
            message.Text = string.Empty;
            heading.Text = map.Name;

            var found = StreamSections.Find(map);
            if (found.Count == 0)
            {
                message.Text = $"No streams of {StreamSections.MIN_NOTES} notes or more in this difficulty: try a harder one.";
                return;
            }

            var hardest = StreamSections.Hardest(found);
            foreach (var section in found)
            {
                var chosen = section;
                string title = $"{trim(map.Name)} · {section.Describe().Split(" · ")[0]}";
                sections.Add(new ListRow(section.Describe() + (section == hardest ? " · the hardest" : string.Empty), () => Chosen?.Invoke(chosen.ToDrill(title))));
            }
        }

        /// <summary>Keeps a title within what a drill allows, with room for where in the map it is.</summary>
        private static string trim(string name) => name.Length <= MapSectionDrill.MAX_TITLE_LENGTH - 12 ? name : name[..(MapSectionDrill.MAX_TITLE_LENGTH - 13)] + "…";

        protected override void Update()
        {
            base.Update();

            // Empty parts take no room (a flow still spaces a present child with nothing in it).
            files.Alpha = files.Count > 0 ? 1 : 0;
            difficulties.Alpha = difficulties.Count > 0 ? 1 : 0;
            sections.Alpha = sections.Count > 0 ? 1 : 0;
            heading.Alpha = heading.Text.ToString().Length > 0 ? 1 : 0;
        }

        private int typed;

        private void scheduleSearch(string query)
        {
            int run = ++typed;
            Scheduler.AddDelayed(() =>
            {
                if (run == typed)
                    _ = Search(query);
            }, search_delay_ms);
        }

        /// <summary>Clears what an open showed (the search results stay until a map's read).</summary>
        private void clear()
        {
            message.Text = string.Empty;
            heading.Text = string.Empty;
            difficulties.Clear();
            sections.Clear();
        }

        protected override void Dispose(bool isDisposing)
        {
            searching?.Cancel();
            searching?.Dispose();
            base.Dispose(isDisposing);
        }

        private static FillFlowContainer list() => new FillFlowContainer
        {
            RelativeSizeAxes = Axes.X,
            AutoSizeAxes = Axes.Y,
            Direction = FillDirection.Vertical,
        };
    }
}
