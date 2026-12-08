using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Offbeat.Core.Drills;
using Offbeat.Game.Store;
using osu.Framework.Allocation;
using osu.Framework.Graphics;
using osu.Framework.Logging;

namespace Offbeat.Game.Online
{
    /// <summary>
    /// Sends runs of ranked drills to the leaderboards. A run counts only if it was exactly a ranked drill (same notes, same
    /// OD), and only its raw taps are sent: the server works out the score. Runs that can't be sent now (offline) are kept
    /// and sent later.
    /// </summary>
    public partial class Submissions : Component
    {
        private static readonly TimeSpan ranked_cache_lifetime = TimeSpan.FromMinutes(10);

        /// <summary>How often to try sending what's waiting (as well as whenever someone signs in).</summary>
        public const double RETRY_INTERVAL_MS = 5 * 60 * 1000;

        private static readonly string client_version =
            typeof(Submissions).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0";

        private readonly Func<Uri, OnlineApi> api;
        private (Uri Server, DateTimeOffset At, IReadOnlyList<RankedDrillInfo> Drills)? ranked;
        private int retrying;

        [Resolved]
        private Account account { get; set; } = null!;

        [Resolved(CanBeNull = true)]
        private RunStore? runs { get; set; }

        public Submissions(Func<Uri, OnlineApi>? api = null)
        {
            this.api = api ?? (server => new OnlineApi(server));
        }

        protected override void LoadComplete()
        {
            base.LoadComplete();

            // Whenever someone's signed in (on start-up, or just now), send what's waiting.
            account.State.BindValueChanged(s =>
            {
                if (s.NewValue == AccountState.SignedIn)
                    RetryPending();
            }, true);

            // Offline at start-up stays "signed in", so don't wait for the state to change: try again now and then.
            Scheduler.AddDelayed(RetryPending, RETRY_INTERVAL_MS, repeat: true);
        }

        /// <summary>The ranked drills on the current server (cached for a few minutes). Empty if there's no server or it can't be reached.</summary>
        public async Task<IReadOnlyList<RankedDrillInfo>> RankedAsync(CancellationToken cancellation = default) =>
            await tryRankedAsync(cancellation).ConfigureAwait(false) ?? Array.Empty<RankedDrillInfo>();

        /// <summary>The ranked drills, or null if they can't be listed right now (and none are cached).</summary>
        private async Task<IReadOnlyList<RankedDrillInfo>?> tryRankedAsync(CancellationToken cancellation = default)
        {
            if (account.Server is not Uri server)
                return null;

            if (ranked is var (cachedServer, at, drills) && cachedServer == server && DateTimeOffset.UtcNow - at < ranked_cache_lifetime)
                return drills;

            try
            {
                using var client = api(server);
                var fresh = await client.RankedDrillsAsync(cancellation).ConfigureAwait(false);
                ranked = (server, DateTimeOffset.UtcNow, fresh);
                return fresh;
            }
            catch (OnlineException e)
            {
                Logger.Log($"Couldn't list ranked drills: {e.Message}");
                return ranked is var (cachedFor, _, cached) && cachedFor == server ? cached : null;
            }
        }

        /// <summary>A ranked drill the player chose to play (from the leaderboards), for the Drills screen to pick up.</summary>
        public RankedDrillInfo? PlayRequest { get; private set; }

        /// <summary>A leaderboard run to race in the requested drill: its id and player.</summary>
        public (long RunId, string Player)? GhostRequest { get; private set; }

        public void RequestPlay(RankedDrillInfo drill, (long RunId, string Player)? ghost = null)
        {
            PlayRequest = drill ?? throw new ArgumentNullException(nameof(drill));
            GhostRequest = ghost;
        }

        /// <summary>Fetches a leaderboard run of <paramref name="drill"/> and replays it, to race.</summary>
        /// <exception cref="OnlineException">It couldn't be fetched.</exception>
        /// <exception cref="FormatException">It isn't of that drill, or can't be read.</exception>
        public async Task<DrillRun> FetchGhostAsync(RankedDrillInfo drill, long runId, CancellationToken cancellation)
        {
            ArgumentNullException.ThrowIfNull(drill);
            if (account.Server is not Uri server)
                throw new OnlineException("No server is set.");
            if (drill.TryReadSpec() is not DrillSpec spec)
                throw new FormatException("This version of Offbeat can't play that drill.");

            using var client = api(server);
            var log = await client.RunLogAsync(runId, cancellation).ConfigureAwait(false);
            if (log.DrillId != drill.Id)
                throw new FormatException("That run is of another drill.");

            byte[] bytes;
            try
            {
                bytes = Convert.FromBase64String(log.Log);
            }
            catch (FormatException)
            {
                throw new FormatException("That run's log can't be read.");
            }

            return DrillLog.Rescore(spec, log.OverallDifficulty, DrillLog.Read(bytes), log.Completed);
        }

        /// <summary>Takes the play request, if there is one.</summary>
        public RankedDrillInfo? TakePlayRequest()
        {
            var request = PlayRequest;
            PlayRequest = null;
            return request;
        }

        /// <summary>Takes the ghost requested with the play request, if there is one.</summary>
        public (long RunId, string Player)? TakeGhostRequest()
        {
            var request = GhostRequest;
            GhostRequest = null;
            return request;
        }

        /// <summary>The ranked drill a run was, if it was exactly one (spec, seed and OD).</summary>
        public static RankedDrillInfo? Match(IEnumerable<RankedDrillInfo> drills, DrillSpec spec, double od) =>
            drills.FirstOrDefault(d => d.OverallDifficulty == od && d.TryReadSpec() is DrillSpec s && s == spec);

        /// <summary>
        /// Sends a just-saved run if it's a ranked drill's. <paramref name="report"/> is told, on the update thread, what
        /// happened (nothing, for a run that isn't ranked).
        /// </summary>
        public void Submit(StoredRun stored, Action<string> report)
        {
            ArgumentNullException.ThrowIfNull(stored);
            ArgumentNullException.ThrowIfNull(report);
            _ = submit(stored, report);
        }

        /// <summary>Sends any runs that couldn't be sent before.</summary>
        public void RetryPending()
        {
            if (Interlocked.Exchange(ref retrying, 1) == 1)
                return;

            _ = retryPending().ContinueWith(_ => Interlocked.Exchange(ref retrying, 0), TaskScheduler.Default);
        }

        private async Task submit(StoredRun stored, Action<string> report)
        {
            try
            {
                if (account.Server is not Uri server || runs == null || stored.Summary.Taps == 0)
                    return;

                var drills = await tryRankedAsync().ConfigureAwait(false);
                if (drills == null)
                {
                    // Can't tell yet whether it was a ranked drill: check again once the server can be reached.
                    runs.MarkUnchecked(stored.Id, server.ToString());
                    return;
                }

                if (Match(drills, stored.Spec, stored.OverallDifficulty) is not RankedDrillInfo drill)
                    return;

                runs.MarkRanked(stored.Id, drill.Id, server.ToString());

                if (account.State.Value != AccountState.SignedIn)
                {
                    Schedule(() => report("A ranked drill: sign in (Account) and it'll go on the leaderboard."));
                    return;
                }

                string result = await send(server, stored.Id, drill.Id).ConfigureAwait(false);
                Schedule(() => report(result));
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                // A background task: never let it take the game down, and never lose the run (it stays stored).
                Logger.Error(e, "Couldn't submit a run.");
            }
        }

        private async Task retryPending()
        {
            try
            {
                if (account.Server is not Uri server || runs == null)
                    return;

                // Runs finished while the ranked drills couldn't be listed.
                var uncheckedRuns = runs.Unchecked(server.ToString());
                if (uncheckedRuns.Count > 0 && await tryRankedAsync().ConfigureAwait(false) is IReadOnlyList<RankedDrillInfo> drills)
                {
                    foreach (var run in uncheckedRuns)
                    {
                        if (run.Summary.Taps > 0 && Match(drills, run.Spec, run.OverallDifficulty) is RankedDrillInfo drill)
                            runs.MarkRanked(run.Id, drill.Id, server.ToString());
                        else
                            runs.SetSubmission(run.Id, "not ranked");
                    }
                }

                foreach (var (id, drillId) in runs.PendingSubmissions(server.ToString()))
                {
                    if (account.State.Value != AccountState.SignedIn || account.SessionToken == null)
                        return;

                    // Stop at a lost connection or session: the rest would fail the same way.
                    if (await send(server, id, drillId).ConfigureAwait(false) is var result && (result.StartsWith("Couldn't reach", StringComparison.Ordinal) || result.Contains("Sign in", StringComparison.Ordinal)))
                        return;
                }
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                Logger.Error(e, "Couldn't send waiting runs.");
            }
        }

        /// <summary>Sends one stored run and records how it went.</summary>
        /// <returns>What to tell the player.</returns>
        private async Task<string> send(Uri server, long id, long drillId)
        {
            if (account.SessionToken is not string session || runs!.Raw(id) is not var (od, completed, log))
                return "Couldn't send this run.";

            try
            {
                using var client = api(server);
                var result = await client.SubmitRunAsync(session, drillId, od, completed, log, client_version, CancellationToken.None).ConfigureAwait(false);

                if (result == null)
                {
                    runs.SetSubmission(id, "duplicate");
                    return "Already on the leaderboard.";
                }

                runs.SetSubmission(id, result.Status);
                return result.Status == "ok"
                    ? "Sent to the leaderboard."
                    : "Sent to the leaderboard, where it's waiting for a review before it's shown.";
            }
            catch (OnlineException e) when (e.Permanent)
            {
                runs.SetSubmission(id, "error: " + e.Message);
                return e.Message;
            }
            catch (OnlineException e)
            {
                // Offline, the server's down, or the session ended: leave it pending, to send later.
                Logger.Log($"Couldn't send run {id}: {e.Message}");
                return e.Unauthorised ? e.Message + " It'll be sent once you do." : "Couldn't reach the server; it'll be sent later.";
            }
        }
    }
}
