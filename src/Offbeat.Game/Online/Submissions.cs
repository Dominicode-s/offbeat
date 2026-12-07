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
        }

        /// <summary>The ranked drills on the current server (cached for a few minutes). Empty if there's no server or it can't be reached.</summary>
        public async Task<IReadOnlyList<RankedDrillInfo>> RankedAsync(CancellationToken cancellation = default)
        {
            if (account.Server is not Uri server)
                return Array.Empty<RankedDrillInfo>();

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
                return ranked?.Drills ?? Array.Empty<RankedDrillInfo>();
            }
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
            if (account.Server is not Uri server || runs == null)
                return;

            var drill = Match(await RankedAsync().ConfigureAwait(false), stored.Spec, stored.OverallDifficulty);
            if (drill == null)
                return;

            if (account.State.Value != AccountState.SignedIn)
            {
                Schedule(() => report("A ranked drill: sign in (Account) to put runs like this on the leaderboard."));
                return;
            }

            runs.MarkRanked(stored.Id, drill.Id, server.ToString());
            string result = await send(server, stored.Id, drill.Id).ConfigureAwait(false);
            Schedule(() => report(result));
        }

        private async Task retryPending()
        {
            if (account.Server is not Uri server || runs == null)
                return;

            foreach (var (id, drillId) in runs.PendingSubmissions(server.ToString()))
            {
                if (account.State.Value != AccountState.SignedIn)
                    return;
                await send(server, id, drillId).ConfigureAwait(false);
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
            catch (OnlineException e) when (e.Permanent || (!e.Unauthorised && e.Message.StartsWith("The server didn't accept", StringComparison.Ordinal)))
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
