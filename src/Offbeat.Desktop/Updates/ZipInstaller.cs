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
        public const string OLD_SUFFIX = ".old";

        private readonly string folder;
        private readonly string exeName;
        private readonly Func<HttpMessageHandler?> handler;
        private readonly Action<string> start;

        /// <param name="exePath">The running exe.</param>
        /// <param name="handler">For tests: answers HTTP instead of the network.</param>
        /// <param name="start">For tests: starts the new exe.</param>
        public ZipInstaller(string exePath, Func<HttpMessageHandler?>? handler = null, Action<string>? start = null)
        {
            this.start = start ?? (exe => Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe) }));
            folder = Path.GetDirectoryName(Path.GetFullPath(exePath)) ?? throw new ArgumentException("No folder.", nameof(exePath));
            exeName = Path.GetFileName(exePath);
            this.handler = handler ?? (() => null);
        }

        /// <summary>Files the last update moved aside: deleted at start, once the old version's gone.</summary>
        public void CleanUp()
        {
            try
            {
                foreach (string old in Directory.EnumerateFiles(folder, "*" + OLD_SUFFIX, SearchOption.AllDirectories))
                    File.Delete(old);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Still in use, or not ours to delete: next time.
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

                byte[] expected = ReleaseFeed.ParseChecksum(await http.GetStringAsync(release.Checksum, cancellation).ConfigureAwait(false));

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
                    int n;
                    while ((n = await source.ReadAsync(buffer, cancellation).ConfigureAwait(false)) > 0)
                    {
                        read += n;
                        if (read > ReleaseFeed.MAX_PACKAGE_BYTES)
                            throw new UpdateException("That update is far too large.");
                        await file.WriteAsync(buffer.AsMemory(0, n), cancellation).ConfigureAwait(false);
                        progress.Report(total > 0 ? Math.Min(1, (double)read / total) : 0);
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
                    if (archive.GetEntry(exeName) == null && archive.GetEntry("Offbeat.exe") == null)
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
            string staging = Path.Combine(folder, STAGING);
            if (!Directory.Exists(staging))
                throw new UpdateException("There's no downloaded update to install.");

            var moved = new System.Collections.Generic.List<(string From, string To)>();
            try
            {
                foreach (string file in Directory.EnumerateFiles(staging, "*", SearchOption.AllDirectories).ToList())
                {
                    string relative = Path.GetRelativePath(staging, file);
                    string target = Path.Combine(folder, relative);
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);

                    if (File.Exists(target))
                    {
                        string aside = target + OLD_SUFFIX;
                        File.Delete(aside);
                        File.Move(target, aside);
                        moved.Add((aside, target));
                    }

                    File.Move(file, target);
                }

                Directory.Delete(staging, recursive: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Put back what was moved, so the installed version still runs.
                foreach (var (aside, target) in moved)
                {
                    try
                    {
                        if (File.Exists(target))
                            File.Delete(target);
                        File.Move(aside, target);
                    }
                    catch (Exception restore) when (restore is IOException or UnauthorizedAccessException)
                    {
                    }
                }

                throw new UpdateException($"Couldn't install the update into {folder}.", e);
            }

            start(Path.Combine(folder, exeName));
        }
    }
}
