using System;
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
        private const string username_setting = "account.username";

        private readonly ICredentialStore credentials;
        private readonly Func<Uri, OnlineApi> api;
        private CancellationTokenSource? signingIn;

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

        public Bindable<AccountState> State { get; } = new Bindable<AccountState>();

        /// <summary>What's happening, or went wrong, for the player to read. Empty when there's nothing to say.</summary>
        public Bindable<string> Message { get; } = new Bindable<string>(string.Empty);

        /// <summary>The server, if one is set.</summary>
        public Uri? Server { get; private set; }

        /// <summary>Who's signed in (their name may be all that's known while the server can't be reached).</summary>
        public string? Username { get; private set; }

        public Player? Player { get; private set; }

        /// <summary>The session token, for calls that need one (leaderboard submissions).</summary>
        public string? SessionToken => Server == null ? null : credentials.Read(credentialKey(Server));

        /// <summary>Set by sign-in when it opens the browser (for tests).</summary>
        public string? LastOpenedUrl { get; private set; }

        protected override void LoadComplete()
        {
            base.LoadComplete();

            Server = OnlineApi.ParseServer(database?.GetSetting(SERVER_SETTING) ?? Environment.GetEnvironmentVariable("OFFBEAT_SERVER"));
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

        /// <summary>Opens osu! in the browser to sign in, and waits for it.</summary>
        public void SignIn()
        {
            if (Server is not Uri server)
            {
                Message.Value = "Set the server's address first.";
                return;
            }

            if (State.Value == AccountState.SigningIn)
                return;

            signingIn = new CancellationTokenSource();
            State.Value = AccountState.SigningIn;
            Message.Value = "Opening osu! in your browser…";
            _ = signIn(server, signingIn.Token);
        }

        /// <summary>Stops waiting for a sign-in.</summary>
        public void CancelSignIn()
        {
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

        private async Task signIn(Uri server, CancellationToken cancellation)
        {
            using var client = api(server);

            try
            {
                var start = await client.StartSignInAsync(cancellation).ConfigureAwait(false);
                var deadline = DateTimeOffset.UtcNow.AddSeconds(start.ExpiresInSeconds);

                Schedule(() =>
                {
                    LastOpenedUrl = start.AuthorizeUrl;
                    host?.OpenUrlExternally(start.AuthorizeUrl);
                    Message.Value = "Waiting for you to sign in with osu! in your browser…";
                });

                while (DateTimeOffset.UtcNow < deadline)
                {
                    await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(start.PollIntervalSeconds, 1, 10)), cancellation).ConfigureAwait(false);
                    var poll = await client.PollSignInAsync(start.LoginId, cancellation).ConfigureAwait(false);

                    switch (poll.Status)
                    {
                        case "pending":
                            continue;

                        case "complete" when poll.SessionToken != null && poll.Player != null:
                            Schedule(() => signedIn(server, poll.SessionToken, poll.Player));
                            return;

                        default:
                            Schedule(() => failed(poll.Error ?? "Sign-in didn't finish. Try again."));
                            return;
                    }
                }

                Schedule(() => failed("The sign-in expired. Try again."));
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
            }
            catch (OnlineException e)
            {
                Schedule(() => failed(e.Message));
            }
        }

        private void signedIn(Uri server, string token, Player player)
        {
            if (Server != server || State.Value != AccountState.SigningIn)
                return; // cancelled, or the server changed, meanwhile

            credentials.Write(credentialKey(server), token);
            database?.SetSetting(username_setting, player.Username);
            Player = player;
            Username = player.Username;
            State.Value = AccountState.SignedIn;
            Message.Value = string.Empty;
        }

        private void failed(string message)
        {
            if (State.Value != AccountState.SigningIn)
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
                    if (Server != server)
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
            signingIn?.Cancel();
            if (Server != null)
                credentials.Delete(credentialKey(Server));
            Player = null;
            Username = null;
            State.Value = AccountState.SignedOut;
        }

        /// <summary>One credential per server, so switching servers never sends a token to the wrong one.</summary>
        private static string credentialKey(Uri server) => $"Offbeat session ({server.Authority})";

        protected override void Dispose(bool isDisposing)
        {
            signingIn?.Cancel();
            signingIn?.Dispose();
            base.Dispose(isDisposing);
        }
    }
}
