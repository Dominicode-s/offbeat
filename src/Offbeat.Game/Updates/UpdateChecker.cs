using System;
using System.Globalization;
using System.Net.Http;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Offbeat.Core.Updates;
using Offbeat.Game.Store;
using osu.Framework.Allocation;
using osu.Framework.Bindables;
using osu.Framework.Graphics;
using osu.Framework.Logging;

namespace Offbeat.Game.Updates
{
    /// <summary>Installs a release: the desktop host's job (it knows where the exe is and how to swap it).</summary>
    public interface IUpdateInstaller
    {
        /// <summary>Downloads the release's package, checks it against its checksum and stages it for <see cref="ApplyAndRestart"/>.</summary>
        /// <exception cref="UpdateException">It couldn't (the message says why, for the player).</exception>
        Task DownloadAsync(Release release, IProgress<double> progress, CancellationToken cancellation);

        /// <summary>Swaps the staged files in and starts the new version; the caller then exits.</summary>
        /// <exception cref="UpdateException">It couldn't.</exception>
        void ApplyAndRestart();
    }

    /// <summary>An update that couldn't be done, with a reason for the player.</summary>
    public sealed class UpdateException : Exception
    {
        public UpdateException(string message, Exception? inner = null)
            : base(message, inner)
        {
        }

        public UpdateException()
        {
        }

        public UpdateException(string message)
            : base(message)
        {
        }
    }

    public enum UpdateState
    {
        /// <summary>Not checked (a development build, or checking is off).</summary>
        Idle,
        Checking,
        UpToDate,
        Available,
        Downloading,

        /// <summary>Downloaded and checked: restart to finish.</summary>
        Ready,
        Failed,
    }

    /// <summary>
    /// Checks GitHub for a newer release (at most once a day, if the player allows it), and downloads and installs one
    /// when asked. Development builds (version 0.0.0) never check.
    /// </summary>
    public partial class UpdateChecker : Component
    {
        public const string AUTO_SETTING = "updates.auto";
        public const string LAST_CHECK_SETTING = "updates.last_check";

        public static readonly TimeSpan CHECK_INTERVAL = TimeSpan.FromDays(1);

        [Resolved(CanBeNull = true)]
        private LocalDatabase? database { get; set; }

        private readonly Func<HttpMessageHandler?> handler;
        private CancellationTokenSource? working;

        /// <param name="installer">How to install; null where updates can't be installed (then they're only announced).</param>
        /// <param name="current">The running version; by default this build's.</param>
        /// <param name="handler">For tests: answers HTTP instead of the network.</param>
        public UpdateChecker(IUpdateInstaller? installer, Version? current = null, Func<HttpMessageHandler?>? handler = null)
        {
            Installer = installer;
            Current = current ?? ReleaseFeed.ParseVersion(typeof(UpdateChecker).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion);
            this.handler = handler ?? (() => null);
        }

        public IUpdateInstaller? Installer { get; }

        /// <summary>This build's version, or null for a development build (0.0.0), which doesn't update.</summary>
        public Version? Current { get; }

        public bool IsDevelopmentBuild => Current is null || Current == new Version(0, 0, 0);

        public Bindable<UpdateState> State { get; } = new Bindable<UpdateState>();

        /// <summary>The release on offer, once one is.</summary>
        public Release? Available { get; private set; }

        /// <summary>Download progress, 0 to 1.</summary>
        public BindableDouble Progress { get; } = new BindableDouble();

        /// <summary>Why the last attempt failed.</summary>
        public string? Problem { get; private set; }

        /// <summary>Called to quit once the new version has been started.</summary>
        public Action? Exit { get; set; }

        /// <summary>Whether to check by itself (on unless the player turns it off).</summary>
        public bool Automatic
        {
            get => database?.GetSetting(AUTO_SETTING) != "0";
            set => database?.SetSetting(AUTO_SETTING, value ? string.Empty : "0");
        }

        protected override void LoadComplete()
        {
            base.LoadComplete();

            if (IsDevelopmentBuild || !Automatic)
                return;

            long last = long.TryParse(database?.GetSetting(LAST_CHECK_SETTING), NumberStyles.Integer, CultureInfo.InvariantCulture, out long ms) ? ms : 0;
            if (DateTimeOffset.UtcNow - DateTimeOffset.FromUnixTimeMilliseconds(last) >= CHECK_INTERVAL)
                Check();
        }

        /// <summary>Looks for a newer release now.</summary>
        public void Check()
        {
            if (IsDevelopmentBuild || State.Value is UpdateState.Checking or UpdateState.Downloading)
                return;

            var token = restart();
            State.Value = UpdateState.Checking;
            database?.SetSetting(LAST_CHECK_SETTING, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture));

            _ = Task.Run(async () =>
            {
                try
                {
                    using var http = client();
                    using var request = new HttpRequestMessage(HttpMethod.Get, ReleaseFeed.LATEST);
                    request.Headers.UserAgent.ParseAdd("Offbeat/" + Current);
                    request.Headers.Accept.ParseAdd("application/vnd.github+json");
                    using var response = await http.SendAsync(request, token).ConfigureAwait(false);

                    // No release yet is a 404: nothing to offer.
                    var release = response.IsSuccessStatusCode ? ReleaseFeed.ParseLatest(await response.Content.ReadAsStringAsync(token).ConfigureAwait(false)) : null;
                    if (!response.IsSuccessStatusCode && response.StatusCode != System.Net.HttpStatusCode.NotFound)
                        throw new HttpRequestException($"GitHub answered {(int)response.StatusCode}.");

                    Schedule(() =>
                    {
                        if (token.IsCancellationRequested)
                            return;
                        Available = release != null && release.Version > Current ? release : null;
                        State.Value = Available != null ? UpdateState.Available : UpdateState.UpToDate;
                    });
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                }
                catch (Exception e)
                {
                    // Anything at all: never left stuck at "Checking".
                    Logger.Log($"Update check failed: {e.GetType().Name}: {e.Message}");
                    fail("Couldn't check for updates.", token);
                }
            }, CancellationToken.None);
        }

        /// <summary>Downloads the release on offer.</summary>
        public void Download()
        {
            if (Installer == null || Available is not Release release || State.Value is UpdateState.Downloading or UpdateState.Ready)
                return;

            var token = restart();
            State.Value = UpdateState.Downloading;
            Progress.Value = 0;
            var progress = new Progress<double>(p => Schedule(() => Progress.Value = p));

            _ = Task.Run(async () =>
            {
                try
                {
                    await Installer.DownloadAsync(release, progress, token).ConfigureAwait(false);
                    Schedule(() =>
                    {
                        if (!token.IsCancellationRequested)
                            State.Value = UpdateState.Ready;
                    });
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                }
                catch (UpdateException e)
                {
                    Logger.Error(e, "Update download failed.");
                    fail(e.Message, token);
                }
                catch (Exception e)
                {
                    Logger.Error(e, "Update download failed.");
                    fail("The update couldn't be downloaded.", token);
                }
            }, CancellationToken.None);
        }

        /// <summary>Installs the downloaded release and restarts into it.</summary>
        public void Restart()
        {
            if (Installer == null || State.Value != UpdateState.Ready)
                return;

            try
            {
                Installer.ApplyAndRestart();
                Exit?.Invoke();
            }
            catch (UpdateException e)
            {
                Logger.Error(e, "Update install failed.");
                Problem = e.Message;
                State.Value = UpdateState.Failed;
            }
        }

        private void fail(string message, CancellationToken token) => Schedule(() =>
        {
            if (token.IsCancellationRequested)
                return;
            Problem = message;
            State.Value = UpdateState.Failed;
        });

        private HttpClient client() => handler() is HttpMessageHandler h
            ? new HttpClient(h, disposeHandler: false) { Timeout = TimeSpan.FromSeconds(20) }
            : new HttpClient { Timeout = TimeSpan.FromSeconds(20) };

        private CancellationToken restart()
        {
            working?.Cancel();
            working = new CancellationTokenSource();
            return working.Token;
        }

        protected override void Dispose(bool isDisposing)
        {
            // Cancelled, not disposed: a request in flight may still hold the token.
            working?.Cancel();
            base.Dispose(isDisposing);
        }
    }
}
