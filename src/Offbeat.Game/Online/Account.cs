using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Offbeat.Game.Store;
using osu.Framework.Allocation;
using osu.Framework.Bindables;
using osu.Framework.Graphics;
using osu.Framework.Logging;
using osu.Framework.Platform;

namespace Offbeat.Game.Online
{
    public enum AccountState
    {
        SignedOut,
        SigningIn,
        SignedIn,
    }

    /// <summary>
    /// The player's Offbeat account: signing in with osu! (in the browser), the session token (kept in the credential
    /// store, never in the database), and who they are. Everything but leaderboards works without it.
    /// </summary>
    public partial class Account : Component
    {
        public const string SERVER_SETTING = "server.url";

        /// <summary>Offbeat's own leaderboard server: where the app points until the player sets another.</summary>
        public const string OFFICIAL_SERVER = "https://offbeat.supple-server.co.uk/";
        private const string username_setting = "account.username";

        private readonly ICredentialStore credentials;
        private readonly Func<Uri, OnlineApi> api;
        private CancellationTokenSource? signingIn;

        /// <summary>Which sign-in is current: a result from an older one (cancelled, or replaced) is ignored.</summary>
        private int generation;

        /// <summary>Only osu!'s own sign-in page is ever opened, whatever a server says.</summary>
        public const string OSU_AUTHORIZE_PREFIX = "https://osu.ppy.sh/oauth/authorize?";

        [Resolved(CanBeNull = true)]
        private LocalDatabase? database { get; set; }

        [Resolved(CanBeNull = true)]
        private GameHost? host { get; set; }

        /// <param name="credentials">Where the session token is kept.</param>
        /// <param name="api">Makes the API client for a server (tests pass one with a fake handler).</param>
        public Account(ICredentialStore credentials, Func<Uri, OnlineApi>? api = null)
        {
            this.credentials = credentials ?? throw new ArgumentNullException(nameof(credentials));
            this.api = api ?? (server => new OnlineApi(server));
        }

        /// <summary>The server to use when none is set (the app passes <see cref="OFFICIAL_SERVER"/>; tests leave it unset).</summary>
        public string? DefaultServer { get; init; }

        public Bindable<AccountState> State { get; } = new Bindable<AccountState>();

        /// <summary>What's happening, or went wrong, for the player to read. Empty when there's nothing to say.</summary>
        public Bindable<string> Message { get; } = new Bindable<string>(string.Empty);

        /// <summary>The server, if one is set.</summary>
        public Uri? Server { get; private set; }

        /// <summary>Who's signed in (their name may be all that's known while the server can't be reached).</summary>
        public string? Username { get; private set; }

        public Player? Player { get; private set; }

        /// <summary>The session token, for calls that need one (leaderboard submissions).</summary>
        public string? SessionToken => Server == null ? null : readToken(Server);

        /// <summary>Set by sign-in when it opens the browser (for tests).</summary>
        public string? LastOpenedUrl { get; private set; }

        protected override void LoadComplete()
        {
            base.LoadComplete();

            Server = OnlineApi.ParseServer(database?.GetSetting(SERVER_SETTING) ?? Environment.GetEnvironmentVariable("OFFBEAT_SERVER") ?? DefaultServer);
            if (Server == null || SessionToken is not string token)
                return;

            // Signed in from last time: say so straight away, then check with the server.
            Username = database?.GetSetting(username_setting);
            State.Value = AccountState.SignedIn;
            _ = checkSession(Server, token);
        }

        /// <summary>Sets the server address.</summary>
        /// <returns>Null if set, or why not.</returns>
        public string? SetServer(string text)
        {
            var server = OnlineApi.ParseServer(text);
            if (server == null)
                return "Use the server's https:// address.";

            if (server != Server)
            {
                signOutLocally();
                Server = server;
                database?.SetSetting(SERVER_SETTING, server.ToString());
            }

            Message.Value = string.Empty;
            return null;
        }

        /// <summary>Opens osu! in the browser to sign in, and waits for the browser to come back.</summary>
        public void SignIn()
        {
            if (Server is not Uri server)
            {
                Message.Value = "Set the server's address first.";
                return;
            }

            if (State.Value == AccountState.SigningIn)
                return;

            // The last one is cancelled, not disposed: its task may still be holding its token.
            signingIn = new CancellationTokenSource();
            int attempt = ++generation;
            State.Value = AccountState.SigningIn;
            Message.Value = "Opening osu! in your browser…";
            _ = signIn(server, attempt, signingIn.Token);
        }

        /// <summary>Stops waiting for a sign-in.</summary>
        public void CancelSignIn()
        {
            generation++;
            signingIn?.Cancel();
            if (State.Value == AccountState.SigningIn)
                State.Value = AccountState.SignedOut;
            Message.Value = string.Empty;
        }

        /// <summary>Signs out here and on the server.</summary>
        public void SignOut()
        {
            if (Server is Uri server && SessionToken is string token)
                _ = signOutOnServer(server, token);

            signOutLocally();
        }

        private async Task signIn(Uri server, int attempt, CancellationToken cancellation)
        {
            try
            {
                using var loopback = new LoopbackListener();
                using var client = api(server);
                var start = await client.StartSignInAsync(loopback.Port, loopback.Tag, cancellation).ConfigureAwait(false);

                if (start.AuthorizeUrl?.StartsWith(OSU_AUTHORIZE_PREFIX, StringComparison.Ordinal) != true)
                {
                    Schedule(() => failed(attempt, "The server sent an unexpected sign-in address, so it wasn't opened."));
                    return;
                }

                Schedule(() =>
                {
                    if (attempt != generation)
                        return;
                    LastOpenedUrl = start.AuthorizeUrl;
                    host?.OpenUrlExternally(start.AuthorizeUrl);
                    Message.Value = "Waiting for you to sign in with osu! in your browser…";
                });

                using var expiry = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
                expiry.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(start.ExpiresInSeconds, 30, 3600)));

                (string? code, string? error) result;
                try
                {
                    result = await loopback.WaitAsync(expiry.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
                {
                    Schedule(() => failed(attempt, "The sign-in expired. Try again."));
                    return;
                }

                if (result.code is not string code)
                {
                    Schedule(() => failed(attempt, describe(result.error)));
                    return;
                }

                var done = await client.CompleteSignInAsync(start.LoginId, code, cancellation).ConfigureAwait(false);
                Schedule(() => signedIn(server, attempt, done.SessionToken, done.Player));
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
            }
            catch (OnlineException e)
            {
                Schedule(() => failed(attempt, e.Message));
            }
            catch (Exception e) when (e is System.Net.Sockets.SocketException or IOException or InvalidOperationException or NullReferenceException)
            {
                Logger.Error(e, "Sign-in failed.");
                Schedule(() => failed(attempt, "Sign-in didn't work. Try again."));
            }
        }

        private static string describe(string? error) => error switch
        {
            "cancelled" => "You cancelled the sign-in.",
            "banned" => "This account can't sign in.",
            "osu-unreachable" => "osu! couldn't be reached to finish signing in. Try again.",
            "expired" => "The sign-in expired. Try again.",
            _ => "osu! didn't sign you in. Try again.",
        };

        private void signedIn(Uri server, int attempt, string token, Player player)
        {
            if (attempt != generation || Server != server || State.Value != AccountState.SigningIn)
                return; // cancelled, replaced, or the server changed, meanwhile

            try
            {
                credentials.Write(credentialKey(server), token);
            }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                Logger.Error(e, "Couldn't keep the session token.");
                failed(attempt, "Signed in, but Windows wouldn't store the session. Try again.");
                return;
            }

            database?.SetSetting(username_setting, player.Username);
            Player = player;
            Username = player.Username;
            State.Value = AccountState.SignedIn;
            Message.Value = string.Empty;
        }

        private void failed(int attempt, string message)
        {
            if (attempt != generation || State.Value != AccountState.SigningIn)
                return;

            State.Value = AccountState.SignedOut;
            Message.Value = message;
        }

        private async Task checkSession(Uri server, string token)
        {
            using var client = api(server);

            try
            {
                var player = await client.MeAsync(token, CancellationToken.None).ConfigureAwait(false);
                Schedule(() =>
                {
                    if (Server != server || State.Value != AccountState.SignedIn)
                        return;
                    Player = player;
                    Username = player.Username;
                    database?.SetSetting(username_setting, player.Username);
                });
            }
            catch (OnlineException e) when (e.Unauthorised)
            {
                Schedule(() =>
                {
                    // Only if it's still that token: the player may have signed out and in again meanwhile.
                    if (Server != server || SessionToken != token)
                        return;
                    signOutLocally();
                    Message.Value = e.Message;
                });
            }
            catch (OnlineException e)
            {
                // Offline, or the server's down: stay signed in; it'll be checked again next time.
                Logger.Log($"Couldn't check the session: {e.Message}");
            }
        }

        private async Task signOutOnServer(Uri server, string token)
        {
            using var client = api(server);
            try
            {
                await client.SignOutAsync(token, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception e) when (e is OnlineException or System.Net.Http.HttpRequestException or TaskCanceledException)
            {
                // The session expires by itself; signing out here is what matters.
            }
        }

        private void signOutLocally()
        {
            generation++;
            signingIn?.Cancel();
            if (Server != null)
            {
                try
                {
                    credentials.Delete(credentialKey(Server));
                }
                catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
                {
                    Logger.Error(e, "Couldn't remove the session token.");
                }
            }

            Player = null;
            Username = null;
            State.Value = AccountState.SignedOut;
        }

        /// <summary>The stored token, or null if there isn't one (or the credential store can't be read).</summary>
        private string? readToken(Uri server)
        {
            try
            {
                string? token = credentials.Read(credentialKey(server));
                return string.IsNullOrEmpty(token) ? null : token;
            }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                Logger.Error(e, "Couldn't read the session token.");
                return null;
            }
        }

        /// <summary>One credential per server, so switching servers never sends a token to the wrong one.</summary>
        private static string credentialKey(Uri server) => $"Offbeat session ({server.Authority})";

        protected override void Dispose(bool isDisposing)
        {
            // Cancelled, not disposed: the sign-in task may still be holding its token.
            signingIn?.Cancel();
            base.Dispose(isDisposing);
        }
    }
}
