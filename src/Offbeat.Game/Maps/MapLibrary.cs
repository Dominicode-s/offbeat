using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using Offbeat.Core.Maps;

namespace Offbeat.Game.Maps
{
    /// <summary>A beatmap difficulty on disk: where it is, and its name from the file ("Artist - Title (Creator) [Version]").</summary>
    public sealed record MapFile(string Path, string Name);

    /// <summary>Finding and opening beatmaps: osu!(stable)'s Songs folder, or a .osu or .osz file the player drops in.</summary>
    public static class MapLibrary
    {
        /// <summary>Most entries read from one .osz: a mapset has a handful of difficulties, not hundreds.</summary>
        private const int max_difficulties = 64;

        /// <summary>osu!(stable)'s Songs folder in its usual place, if it's there.</summary>
        public static string? StableSongsFolder()
        {
            string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "osu!", "Songs");
            return Directory.Exists(folder) ? folder : null;
        }

        /// <summary>
        /// Difficulties in <paramref name="songsFolder"/> whose mapset folder or file name has every word of
        /// <paramref name="query"/> in it, sorted by name, at most <paramref name="max"/>.
        /// </summary>
        public static IReadOnlyList<MapFile> Search(string songsFolder, string query, int max = 40, CancellationToken cancellation = default)
        {
            ArgumentNullException.ThrowIfNull(songsFolder);
            string[] words = (query ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0)
                return Array.Empty<MapFile>();

            var found = new List<MapFile>();
            IEnumerable<string> sets;

            try
            {
                sets = Directory.EnumerateDirectories(songsFolder);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return Array.Empty<MapFile>();
            }

            // Every folder is looked at (names only, which is quick), so a broad search finds the best matches, not the
            // first folders on disk.
            foreach (string set in sets)
            {
                cancellation.ThrowIfCancellationRequested();
                string setName = Path.GetFileName(set);

                try
                {
                    foreach (string file in Directory.EnumerateFiles(set, "*.osu"))
                    {
                        string name = Path.GetFileNameWithoutExtension(file);
                        if (words.All(w => name.Contains(w, StringComparison.OrdinalIgnoreCase) || setName.Contains(w, StringComparison.OrdinalIgnoreCase)))
                            found.Add(new MapFile(file, name));
                    }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    // One folder that can't be read is skipped, not the whole search.
                }
            }

            return found.OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase).Take(max).ToList();
        }

        /// <summary>The difficulties in a .osu (one) or .osz (each .osu inside it).</summary>
        /// <exception cref="FormatException">It can't be read as either; the message says why.</exception>
        public static IReadOnlyList<(string Name, OsuBeatmap Map)> Open(string path)
        {
            ArgumentNullException.ThrowIfNull(path);

            try
            {
                if (path.EndsWith(".osu", StringComparison.OrdinalIgnoreCase))
                    return new[] { named(OsuBeatmap.Parse(readText(File.OpenRead(path), new FileInfo(path).Length))) };

                if (path.EndsWith(".osz", StringComparison.OrdinalIgnoreCase))
                {
                    using var zip = ZipFile.OpenRead(path);
                    var maps = new List<(string, OsuBeatmap)>();
                    foreach (var entry in zip.Entries.Where(e => e.FullName.EndsWith(".osu", StringComparison.OrdinalIgnoreCase)).Take(max_difficulties))
                    {
                        try
                        {
                            maps.Add(named(OsuBeatmap.Parse(readText(entry.Open(), entry.Length))));
                        }
                        catch (FormatException)
                        {
                            // A catch or mania difficulty in the set: leave it out.
                        }
                    }

                    return maps.Count > 0 ? maps.OrderBy(m => m.Item1, StringComparer.OrdinalIgnoreCase).ToList() : throw new FormatException("That mapset has no osu!standard or osu!taiko difficulties.");
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                throw new FormatException($"Couldn't read {Path.GetFileName(path)}: {e.Message}", e);
            }

            throw new FormatException("Choose a .osu or .osz file.");

            static (string, OsuBeatmap) named(OsuBeatmap map) => (map.Name, map);
        }

        /// <summary>Reads a file (of <paramref name="length"/> bytes) as text, refusing anything too big to be a beatmap.</summary>
        private static string readText(Stream stream, long length)
        {
            using (stream)
            {
                if (length > OsuBeatmap.MAX_LENGTH)
                    throw new FormatException("That file is too big to be a beatmap.");

                using var reader = new StreamReader(stream);
                return reader.ReadToEnd();
            }
        }
    }

    /// <summary>A beatmap file the player dropped on the window, waiting for the Drills screen to open it.</summary>
    public sealed partial class MapImports : osu.Framework.Graphics.Component
    {
        private string? pending;

        /// <summary>Raised when a file is dropped, for a Drills screen that's already open.</summary>
        public event Action<string>? Requested;

        /// <summary>Whether a path is a beatmap file Offbeat can open.</summary>
        public static bool IsBeatmap(string path) =>
            path.EndsWith(".osu", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".osz", StringComparison.OrdinalIgnoreCase);

        public void Request(string path)
        {
            pending = path;
            Requested?.Invoke(path);
        }

        /// <summary>The file waiting to be opened, once.</summary>
        public string? Take()
        {
            string? path = pending;
            pending = null;
            return path;
        }
    }
}
