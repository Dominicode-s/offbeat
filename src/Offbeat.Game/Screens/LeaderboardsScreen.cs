using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Offbeat.Core.Drills;
using Offbeat.Game.Graphics;
using Offbeat.Game.Online;
using Offbeat.Game.Shell;
using osu.Framework.Allocation;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Graphics.Shapes;
using osu.Framework.Graphics.Sprites;

namespace Offbeat.Game.Screens
{
    /// <summary>
    /// The ranked drills' leaderboards: everyone's best runs, or your country's, your osu! rank bracket's, or the players
    /// you follow. Your own place is always shown. Play a ranked drill from here to get on the board.
    /// </summary>
    public partial class LeaderboardsScreen : OffbeatScreen
    {
        private static readonly CultureInfo invariant = CultureInfo.InvariantCulture;

        private static readonly (string Value, string Label)[] scopes =
        {
            ("global", "Global"),
            ("country", "Country"),
            ("bracket", "Rank bracket"),
            ("friends", "Following"),
        };

        public override string Title => "Leaderboards";

        [Resolved]
        private Account account { get; set; } = null!;

        [Resolved]
        private Submissions submissions { get; set; } = null!;

        [Resolved(CanBeNull = true)]
        private OffbeatShell? shell { get; set; }

        /// <summary>Makes the API client (tests swap it).</summary>
        public Func<Uri, OnlineApi> Api { get; init; } = server => new OnlineApi(server);

        private FillFlowContainer drillList = null!, table = null!, paging = null!, headingRow = null!;
        private OffbeatButton setServer = null!;
        private Choice<string> scope = null!;
        private SpriteText status = null!, heading = null!;
        private OffbeatButton play = null!;
        private IReadOnlyList<RankedDrillInfo> drills = Array.Empty<RankedDrillInfo>();
        private Challenge? challenge;

        /// <summary>This week's challenge, if the server has one.</summary>
        public Challenge? WeeklyChallenge => challenge;
        private HashSet<long> following = new HashSet<long>();
        private CancellationTokenSource? loading;
        private int page = 1;

        /// <summary>The drill shown.</summary>
        public RankedDrillInfo? Drill { get; private set; }

        /// <summary>The board shown (for tests).</summary>
        public Board? Board { get; private set; }

        [BackgroundDependencyLoader]
        private void load()
        {
            Body.Child = new FillFlowContainer
            {
                RelativeSizeAxes = Axes.X,
                AutoSizeAxes = Axes.Y,
                Direction = FillDirection.Vertical,
                Spacing = new osuTK.Vector2(0, 20),
                Children = new Drawable[]
                {
                    drillList = new FillFlowContainer
                    {
                        RelativeSizeAxes = Axes.X,
                        AutoSizeAxes = Axes.Y,
                        Direction = FillDirection.Full,
                        Spacing = new osuTK.Vector2(8),
                    },
                    headingRow = new FillFlowContainer
                    {
                        AutoSizeAxes = Axes.Both,
                        Direction = FillDirection.Horizontal,
                        Spacing = new osuTK.Vector2(24, 0),
                        Alpha = 0,
                        Children = new Drawable[]
                        {
                            heading = new SpriteText
                            {
                                Anchor = Anchor.CentreLeft,
                                Origin = Anchor.CentreLeft,
                                Font = OffbeatFont.Sans(OffbeatFont.LEAD, FontWeight.Medium),
                                Colour = OffbeatColours.PAPER,
                            },
                            play = new OffbeatButton("Play this drill", playDrill, primary: true) { Anchor = Anchor.CentreLeft, Origin = Anchor.CentreLeft, Alpha = 0 },
                        },
                    },
                    scope = new Choice<string>(scopes, "global"),
                    status = new SpriteText { Font = OffbeatFont.Sans(OffbeatFont.BODY), Colour = OffbeatColours.MUTED },
                    setServer = new OffbeatButton("Go to Account", () => shell?.NavigateTo("Account")) { Alpha = 0 },
                    table = new FillFlowContainer
                    {
                        RelativeSizeAxes = Axes.X,
                        AutoSizeAxes = Axes.Y,
                        Direction = FillDirection.Vertical,
                    },
                    paging = new FillFlowContainer
                    {
                        AutoSizeAxes = Axes.Both,
                        Direction = FillDirection.Horizontal,
                        Spacing = new osuTK.Vector2(8, 0),
                    },
                },
            };

            scope.Changed += _ =>
            {
                page = 1;
                refresh();
            };
        }

        protected override void LoadComplete()
        {
            base.LoadComplete();

            if (account.Server == null)
            {
                status.Text = "Set the server on the Account screen to see the leaderboards.";
                scope.Hide();
                setServer.Show();
                return;
            }

            status.Text = "Loading…";
            _ = loadDrills();
        }

        /// <summary>Shows <paramref name="drill"/>'s board.</summary>
        public void Show(RankedDrillInfo drill)
        {
            Drill = drill ?? throw new ArgumentNullException(nameof(drill));
            page = 1;
            heading.Text = drill.Title + (drill.OverallDifficulty == 8 ? string.Empty : $" · OD {drill.OverallDifficulty.ToString(invariant)}")
                           + (challenge?.Drill.Id == drill.Id ? " · " + EndsIn(challenge.EndsAt) : string.Empty);
            play.Alpha = drill.TryReadSpec() != null ? 1 : 0;
            headingRow.Show();
            refresh();
        }

        private async Task loadDrills()
        {
            drills = await submissions.RankedAsync().ConfigureAwait(false);
            var friends = await friendsAsync().ConfigureAwait(false);
            var week = await challengeAsync().ConfigureAwait(false);

            Schedule(() =>
            {
                following = friends;
                challenge = week;
                drillList.Clear();

                // This week's challenge first; a past week's (still in a cached list across Monday) left out.
                if (week != null)
                {
                    drills = drills.Where(d => d.Id != week.Drill.Id && !d.Title.StartsWith("Weekly challenge", StringComparison.Ordinal))
                                   .Prepend(week.Drill).ToList();
                }

                if (drills.Count == 0)
                {
                    status.Text = "No leaderboards right now (the server may be unreachable).";
                    scope.Hide();
                    return;
                }

                foreach (var drill in drills)
                {
                    var chosen = drill;
                    drillList.Add(new OffbeatButton(drill.Id == week?.Drill.Id ? "This week's challenge" : drill.Title, () => Show(chosen)));
                }

                Show(drills[0]);
            });
        }

        /// <summary>"ends in 3 days", "ends in 5 hours"…</summary>
        internal static string EndsIn(DateTimeOffset end, DateTimeOffset? now = null)
        {
            var left = end - (now ?? DateTimeOffset.UtcNow);
            if (left <= TimeSpan.Zero)
                return "ended";
            if (left.TotalDays >= 2)
                return $"ends in {(int)left.TotalDays} days";
            if (left.TotalHours >= 2)
                return $"ends in {(int)left.TotalHours} hours";
            return "ends within the next two hours";
        }

        private async Task<Challenge?> challengeAsync()
        {
            if (account.Server is not Uri server)
                return null;

            try
            {
                using var client = Api(server);
                return await client.CurrentChallengeAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (OnlineException)
            {
                return null;
            }
        }

        private async Task<HashSet<long>> friendsAsync()
        {
            if (account.Server is not Uri server || account.SessionToken is not string session)
                return new HashSet<long>();

            try
            {
                using var client = Api(server);
                return (await client.FriendsAsync(session, CancellationToken.None).ConfigureAwait(false)).Select(p => p.Id).ToHashSet();
            }
            catch (OnlineException)
            {
                return new HashSet<long>();
            }
        }

        private void refresh()
        {
            if (Drill is not RankedDrillInfo drill || account.Server is not Uri server)
                return;

            loading?.Cancel();
            loading = new CancellationTokenSource();
            var token = loading.Token;
            string chosenScope = scope.Current;
            int chosenPage = page;
            string? session = account.SessionToken;
            status.Text = "Loading…";

            _ = Task.Run(async () =>
            {
                try
                {
                    using var client = Api(server);
                    var board = await client.LeaderboardAsync(drill.Id, chosenScope, chosenPage, session, token).ConfigureAwait(false);
                    Schedule(() =>
                    {
                        if (!token.IsCancellationRequested)
                            show(drill, board);
                    });
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                }
                catch (OnlineException e)
                {
                    Schedule(() =>
                    {
                        if (token.IsCancellationRequested)
                            return;
                        Board = null;
                        table.Clear();
                        paging.Clear();
                        status.Text = chosenScope switch
                        {
                            "friends" when session == null => "Sign in to see the players you follow.",
                            "country" or "bracket" when session == null => "Sign in to see your country's and your rank bracket's boards.",
                            _ => e.Message,
                        };
                    });
                }
            }, CancellationToken.None);
        }

        private void show(RankedDrillInfo drill, Board board)
        {
            Board = board;
            table.Clear();
            paging.Clear();

            string scopeName = board.Scope switch
            {
                "country" => $"in {board.Filter}",
                "bracket" => $"among {board.Filter}-digit osu! ranks",
                "friends" => "among the players you follow",
                _ => "worldwide",
            };
            status.Text = board.Total == 0
                ? $"Nobody's on this board yet ({scopeName}). Play the drill to be first."
                : $"{board.Total.ToString("N0", invariant)} {(board.Total == 1 ? "player" : "players")} {scopeName}.";

            // Paging first: even a page that came back empty (the board shrank) needs a way back.
            if (board.Page > 1)
                paging.Add(new OffbeatButton("Previous", () => { page--; refresh(); }));
            if ((long)board.Page * board.PageSize < board.Total)
                paging.Add(new OffbeatButton("Next", () => { page++; refresh(); }));

            if (board.Entries.Count == 0 && board.Me == null)
                return;

            var spec = drill.TryReadSpec();
            table.Add(row(null, spec, header: true));
            foreach (var entry in board.Entries)
                table.Add(row(entry, spec, mine: entry.Player.Id == board.Me?.Player.Id));

            // Your place, even when it's not on this page.
            if (board.Me is BoardEntry me && !board.Entries.Contains(me))
            {
                table.Add(new Box { RelativeSizeAxes = Axes.X, Height = 1, Colour = OffbeatColours.RULE, Margin = new MarginPadding { Vertical = 6 } });
                table.Add(row(me, spec, mine: true));
            }
        }

        /// <summary>A row: rank, player, the drill's result, UR, date, and follow (signed in).</summary>
        private Container row(BoardEntry? entry, DrillSpec? spec, bool header = false, bool mine = false)
        {
            var colour = header ? OffbeatColours.MUTED : OffbeatColours.PAPER;
            float size = header ? OffbeatFont.LABEL : OffbeatFont.BODY;

            SpriteText cell(string text, float width, bool mono = false) => new SpriteText
            {
                Text = text,
                Width = width,
                Truncate = true,
                Font = mono && !header ? OffbeatFont.Mono(size) : OffbeatFont.Sans(size),
                Colour = colour,
            };

            var cells = new FillFlowContainer
            {
                AutoSizeAxes = Axes.Both,
                Direction = FillDirection.Horizontal,
                Spacing = new osuTK.Vector2(16, 0),
                Children = new Drawable[]
                {
                    cell(header ? "#" : entry!.Rank.ToString("N0", invariant), 64, mono: true),
                    cell(header ? "Player" : entry!.Player.Username, 220),
                    cell(header ? "Country" : entry!.Player.Country ?? "–", 64),
                    cell(header ? headlineName(spec) : headline(spec, entry!), 120, mono: true),
                    cell(header ? "UR" : (spec is BpmLadderDrill ? entry!.TopSetUnstableRate : entry!.UnstableRate).ToString("0", invariant), 64, mono: true),
                    cell(header ? "When" : entry!.SubmittedAt.ToLocalTime().ToString("d MMM yyyy", invariant), 120),
                },
            };

            if (!header)
            {
                long runId = entry!.RunId;
                string player = entry.Player.Username;
                cells.Add(new OffbeatButton("Race", () => Race(runId, player)) { Y = -8 });
            }

            if (!header && account.State.Value == AccountState.SignedIn && !mine)
            {
                long id = entry!.Player.Id;
                bool followed = following.Contains(id);
                cells.Add(new OffbeatButton(followed ? "Following" : "Follow", () => setFollowing(id, !followed)) { Y = -8 });
            }

            return new Container
            {
                RelativeSizeAxes = Axes.X,
                Height = 32,
                Children = new Drawable[]
                {
                    // Your own row is marked with a hairline, not colour: the accent is the screen's one action.
                    new Box { RelativeSizeAxes = Axes.Both, Colour = OffbeatColours.SURFACE, Alpha = mine ? 1 : 0 },
                    cells.With(c =>
                    {
                        c.Anchor = Anchor.CentreLeft;
                        c.Origin = Anchor.CentreLeft;
                        c.X = 8;
                    }),
                },
            };
        }

        private static string headlineName(DrillSpec? spec) => spec switch
        {
            SpeedTestDrill => "Taps/s",
            BpmLadderDrill => "Top BPM",
            AlternateCheckDrill { Strict: false } => "Keyed acc.",
            _ => "Accuracy",
        };

        private static string headline(DrillSpec? spec, BoardEntry e) => spec switch
        {
            SpeedTestDrill => e.TapsPerSecond.ToString("0.00", invariant),
            BpmLadderDrill => e.TopBpm.ToString("0.#", invariant),
            AlternateCheckDrill { Strict: false } => (e.KeyedAccuracy * 100).ToString("0.00", invariant) + "%",
            _ => (e.Accuracy * 100).ToString("0.00", invariant) + "%",
        };

        private void setFollowing(long playerId, bool follow)
        {
            if (account.Server is not Uri server || account.SessionToken is not string session)
                return;

            _ = Task.Run(async () =>
            {
                try
                {
                    using var client = Api(server);
                    await client.SetFollowingAsync(session, playerId, follow, CancellationToken.None).ConfigureAwait(false);
                    Schedule(() =>
                    {
                        if (follow)
                            following.Add(playerId);
                        else
                            following.Remove(playerId);
                        refresh();
                    });
                }
                catch (OnlineException e)
                {
                    Schedule(() => status.Text = e.Message);
                }
            });
        }

        /// <summary>Plays the drill with a leaderboard run as a ghost to race.</summary>
        public void Race(long runId, string player)
        {
            if (Drill == null)
                return;

            submissions.RequestPlay(Drill, (runId, player));
            shell?.NavigateTo("Drills");
        }

        private void playDrill()
        {
            if (Drill == null)
                return;

            submissions.RequestPlay(Drill);
            shell?.NavigateTo("Drills");
        }

        protected override void Dispose(bool isDisposing)
        {
            // Cancelled, not disposed: a request in flight may still be holding its token.
            loading?.Cancel();
            base.Dispose(isDisposing);
        }
    }
}
