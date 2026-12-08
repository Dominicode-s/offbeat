using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Offbeat.Core.Updates;
using Offbeat.Game.Updates;

namespace Offbeat.Desktop.Updates
{
    /// <summary>
    /// Installs a release next to the running exe: downloads the zip, checks its SHA-256 against the release's checksum,
    /// unpacks it into a staging folder beside the exe, and on restart renames the running files aside (Windows allows
    /// renaming a running exe, not overwriting it), moves the new ones in and starts the new exe. The old files are deleted
    /// on the next start.
    /// </summary>
    internal sealed class ZipInstaller : IUpdateInstaller
    {
        public const string STAGING = "update-staging";
        public const string OLD_SUFFIX = ".offbeat-old";

        /// <summary>Lists the files an update moved aside, so only those are deleted afterwards.</summary>
        public const string MOVED_LIST = "update-moved.txt";

        /// <summary>Passed to the new version, with this process's id: it waits for this one to exit before starting.</summary>
        public const string AFTER_UPDATE = "--after-update=";

        /// <summary>The package's exe, installed as whatever the running exe is called ("Offbeat (1).exe" from a browser).</summary>
        public const string PACKAGE_EXE = "Offbeat.exe";

        private readonly string folder;
        private readonly string exeName;
        private readonly string[] arguments;
        private readonly Func<HttpMessageHandler?> handler;
        private readonly Action<string, string[]> start;
        private bool applied;

        /// <param name="exePath">The running exe.</param>
        /// <param name="arguments">Its command line, passed on to the new version (e.g. --portable).</param>
        /// <param name="handler">For tests: answers HTTP instead of the network.</param>
        /// <param name="start">For tests: starts the new exe with its arguments.</param>
        public ZipInstaller(string exePath, string[]? arguments = null, Func<HttpMessageHandler?>? handler = null, Action<string, string[]>? start = null)
        {
            this.arguments = arguments ?? Array.Empty<string>();
            this.start = start ?? ((exe, args) =>
            {
                var info = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe) };
                foreach (string a in args)
                    info.ArgumentList.Add(a);
                Process.Start(info);
            });
            folder = Path.GetDirectoryName(Path.GetFullPath(exePath)) ?? throw new ArgumentException("No folder.", nameof(exePath));
            exeName = Path.GetFileName(exePath);
            this.handler = handler ?? (() => null);
        }

        /// <summary>
        /// Deletes exactly the files the last update moved aside (as it listed them), once the old version's gone. Nothing
        /// else in the folder is touched: Offbeat may well be running from Downloads.
        /// </summary>
        public void CleanUp()
        {
            string list = Path.Combine(folder, MOVED_LIST);
            string[] moved;
            try
            {
                moved = File.Exists(list) ? File.ReadAllLines(list) : Array.Empty<string>();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return;
            }

            bool all = true;
            foreach (string relative in moved)
            {
                string path = Path.GetFullPath(Path.Combine(folder, relative));
                if (!relative.EndsWith(OLD_SUFFIX, StringComparison.Ordinal) || !path.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    continue;

                try
                {
                    File.Delete(path);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    all = false;
                }
            }

            if (all)
            {
                try
                {
                    File.Delete(list);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                }
            }
        }

        public async Task DownloadAsync(Release release, IProgress<double> progress, CancellationToken cancellation)
        {
            ArgumentNullException.ThrowIfNull(release);
            if (!ReleaseFeed.IsGitHub(release.Package) || !ReleaseFeed.IsGitHub(release.Checksum))
                throw new UpdateException("That update isn't from GitHub.");

            string staging = Path.Combine(folder, STAGING);
            string zip = Path.Combine(Path.GetTempPath(), $"offbeat-{release.Version}-{Guid.NewGuid():N}.zip");

            try
            {
                using var http = handler() is HttpMessageHandler h ? new HttpClient(h, disposeHandler: false) : new HttpClient();
                http.Timeout = TimeSpan.FromMinutes(10);
                http.DefaultRequestHeaders.UserAgent.ParseAdd("Offbeat-updater");

                byte[] expected = ReleaseFeed.ParseChecksum(await readSmallAsync(http, release.Checksum, cancellation).ConfigureAwait(false));

                using (var response = await http.GetAsync(release.Package, HttpCompletionOption.ResponseHeadersRead, cancellation).ConfigureAwait(false))
                {
                    response.EnsureSuccessStatusCode();
                    long total = response.Content.Headers.ContentLength ?? release.PackageSize;
                    if (total > ReleaseFeed.MAX_PACKAGE_BYTES)
                        throw new UpdateException("That update is far too large.");

                    await using var source = await response.Content.ReadAsStreamAsync(cancellation).ConfigureAwait(false);
                    await using var file = File.Create(zip);
                    var buffer = new byte[81920];
                    long read = 0;
                    int n, percent = -1;
                    while ((n = await source.ReadAsync(buffer, cancellation).ConfigureAwait(false)) > 0)
                    {
                        read += n;
                        if (read > ReleaseFeed.MAX_PACKAGE_BYTES)
                            throw new UpdateException("That update is far too large.");
                        await file.WriteAsync(buffer.AsMemory(0, n), cancellation).ConfigureAwait(false);
                        // Whole percents only: each report redraws the panel.
                        int now = total > 0 ? (int)Math.Min(100, read * 100 / total) : 0;
                        if (now != percent)
                            progress.Report((percent = now) / 100.0);
                    }
                }

                await using (var check = File.OpenRead(zip))
                {
                    if (!ReleaseFeed.Matches(check, expected))
                        throw new UpdateException("The download didn't match its checksum, so it wasn't installed. Try again later.");
                }

                if (Directory.Exists(staging))
                    Directory.Delete(staging, recursive: true);
                Directory.CreateDirectory(staging);

                using (var archive = ZipFile.OpenRead(zip))
                {
                    if (archive.GetEntry(PACKAGE_EXE) == null)
                        throw new UpdateException("That update has no Offbeat in it.");

                    foreach (var entry in archive.Entries)
                    {
                        string target = Path.GetFullPath(Path.Combine(staging, entry.FullName));
                        if (!target.StartsWith(Path.GetFullPath(staging) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                            throw new UpdateException("That update has files outside its folder, so it wasn't installed.");
                        if (entry.FullName.EndsWith('/'))
                            continue;
                        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                        entry.ExtractToFile(target, overwrite: true);
                    }
                }

                progress.Report(1);
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !cancellation.IsCancellationRequested)
            {
                throw new UpdateException("Couldn't download the update. Check your connection and try again.", e);
            }
            catch (FormatException e)
            {
                throw new UpdateException("The update's checksum couldn't be read.", e);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                throw new UpdateException(e is UnauthorizedAccessException
                    ? $"Offbeat can't write to {folder}. Download the new version from GitHub instead."
                    : "Couldn't unpack the update.", e);
            }
            finally
            {
                try
                {
                    File.Delete(zip);
                }
                catch (IOException)
                {
                }
            }
        }

        public void ApplyAndRestart()
        {
            if (applied)
                return;

            string staging = Path.Combine(folder, STAGING);
            if (!Directory.Exists(staging))
                throw new UpdateException("There's no downloaded update to install.");

            // Each step, so a failure partway can be undone: (installed file, where the old one went or null if it was new, the staged file).
            var steps = new System.Collections.Generic.List<(string Target, string? Aside, string Staged)>();
            try
            {
                foreach (string file in Directory.EnumerateFiles(staging, "*", SearchOption.AllDirectories).ToList())
                {
                    string relative = Path.GetRelativePath(staging, file);
                    string target = relative.Equals(PACKAGE_EXE, StringComparison.OrdinalIgnoreCase) ? Path.Combine(folder, exeName) : Path.Combine(folder, relative);
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);

                    string? aside = null;
                    if (File.Exists(target))
                    {
                        aside = target + OLD_SUFFIX;
                        File.Delete(aside);
                        File.Move(target, aside);
                    }

                    // Recorded before the move in: if that fails, the file moved aside still has to come back.
                    steps.Add((target, aside, file));
                    File.Move(file, target);
                }

                File.WriteAllLines(Path.Combine(folder, MOVED_LIST), steps.Where(s => s.Aside != null).Select(s => Path.GetRelativePath(folder, s.Aside!)));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Put everything back as it was, so the installed version still runs (and the staged update can be tried again).
                foreach (var (target, aside, staged) in Enumerable.Reverse(steps))
                {
                    // Separately: whatever happens to the new file, the old one goes back.
                    try
                    {
                        if (File.Exists(target) && (aside != null || !File.Exists(staged)))
                            File.Move(target, staged, overwrite: true);
                    }
                    catch (Exception restore) when (restore is IOException or UnauthorizedAccessException)
                    {
                    }

                    try
                    {
                        if (aside != null)
                            File.Move(aside, target, overwrite: true);
                    }
                    catch (Exception restore) when (restore is IOException or UnauthorizedAccessException)
                    {
                    }
                }

                throw new UpdateException($"Couldn't install the update into {folder}.", e);
            }

            // Installed: the staging folder's only tidying now, and its failing mustn't undo anything.
            try
            {
                Directory.Delete(staging, recursive: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                osu.Framework.Logging.Logger.Log($"Couldn't remove {staging}: {e.Message}");
            }

            applied = true;
            var args = arguments.Where(a => !a.StartsWith(AFTER_UPDATE, StringComparison.Ordinal)).Append(AFTER_UPDATE + Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
            try
            {
                start(Path.Combine(folder, exeName), args.ToArray());
            }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
            {
                throw new UpdateException("The update is installed, but the new version couldn't be started. Restart Offbeat to finish.", e);
            }
        }

        /// <summary>A small text file (a checksum), refusing anything large.</summary>
        private static async Task<string> readSmallAsync(HttpClient http, Uri uri, CancellationToken cancellation)
        {
            using var response = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancellation).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            await using var body = await response.Content.ReadAsStreamAsync(cancellation).ConfigureAwait(false);
            var buffer = new byte[4096];
            int total = 0, n;
            while ((n = await body.ReadAsync(buffer.AsMemory(total), cancellation).ConfigureAwait(false)) > 0)
            {
                total += n;
                if (total == buffer.Length)
                    throw new FormatException("That checksum file is too large.");
            }

            return System.Text.Encoding.UTF8.GetString(buffer, 0, total);
        }
    }
}
