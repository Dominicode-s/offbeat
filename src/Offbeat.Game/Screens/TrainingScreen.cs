using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Offbeat.Core.Training;
using Offbeat.Game.Audio;
using Offbeat.Game.Drills;
using Offbeat.Game.Graphics;
using Offbeat.Game.Online;
using Offbeat.Game.Reminders;
using Offbeat.Game.Shell;
using Offbeat.Game.Store;
using Offbeat.Game.Training;
using osu.Framework.Allocation;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Graphics.Sprites;
using osu.Framework.Logging;
using osu.Framework.Platform;
using osu.Framework.Screens;

namespace Offbeat.Game.Screens
{
    /// <summary>
    /// Training plans: follow one (a starter plan or your own) and do its sessions in order, or make your own.
    /// </summary>
    public partial class TrainingScreen : OffbeatScreen
    {
        public override string Title => "Training";

        [Resolved(CanBeNull = true)]
        private PlanStore? plans { get; set; }

        [Resolved(CanBeNull = true)]
        private ProfileStore? profiles { get; set; }

        [Resolved(CanBeNull = true)]
        private AudioOutputMonitor? output { get; set; }

        [Resolved(CanBeNull = true)]
        private OffbeatShell? shell { get; set; }

        [Resolved(CanBeNull = true)]
        private ReminderService? reminders { get; set; }

        [Resolved(CanBeNull = true)]
        private Account? account { get; set; }

        [Resolved(CanBeNull = true)]
        private Presence.RichPresence? presence { get; set; }

        [Resolved(CanBeNull = true)]
        private LocalDatabase? database { get; set; }

        [Resolved(CanBeNull = true)]
        private RunStore? runs { get; set; }

        [Resolved(CanBeNull = true)]
        private Clipboard? clipboard { get; set; }

        /// <summary>How the server's reached (tests swap it).</summary>
        public Func<Uri, OnlineApi> Api { get; init; } = server => new OnlineApi(server);

        private OffbeatTextBox importCode = null!;
        private CancellationTokenSource? importing;
        private CancellationTokenSource? publishing;

        /// <summary>What the last import or share said (for tests).</summary>
        public string Message => message.Text.ToString();

        /// <summary>The reminder hour choice (-1 for off), shown when there's a tray icon to remind from.</summary>
        public Choice<int>? ReminderHour { get; private set; }

        /// <summary>The "when you close Offbeat" choice.</summary>
        public Choice<bool>? KeepInTray { get; private set; }

        private FillFlowContainer browse = null!, planList = null!, details = null!;
        private readonly Dictionary<string, ListRow> planRows = new Dictionary<string, ListRow>();

        /// <summary>Lines that belong together: closer to each other than to the next group.</summary>
        private static FillFlowContainer group(params Drawable[] children) => new FillFlowContainer
        {
            RelativeSizeAxes = Axes.X,
            AutoSizeAxes = Axes.Y,
            Direction = FillDirection.Vertical,
            Spacing = new osuTK.Vector2(0, 8),
            Children = children,
        };
        private Container running = null!, editing = null!;
        private SpriteText current = null!, message = null!;
        private OffbeatButton startNext = null!;

        /// <summary>The plan whose details are shown.</summary>
        public PlanEntry? Selected { get; private set; }

        /// <summary>The session being played, if one is.</summary>
        public SessionRunner? Runner { get; private set; }

        /// <summary>The selected plan's "adjust the tempo as you go" choice, if it has targets to go by.</summary>
        public Choice<bool>? Overload { get; private set; }

        /// <summary>The plan editor, while open.</summary>
        public PlanEditor? Editor { get; private set; }

        [BackgroundDependencyLoader]
        private void load()
        {
            Body.Child = new Container
            {
                RelativeSizeAxes = Axes.X,
                AutoSizeAxes = Axes.Y,
                Children = new Drawable[]
                {
                    browse = new FillFlowContainer
                    {
                        RelativeSizeAxes = Axes.X,
                        AutoSizeAxes = Axes.Y,
                        Direction = FillDirection.Vertical,
                        Spacing = new osuTK.Vector2(0, 40),
                        Children = new Drawable[]
                        {
                            new FillFlowContainer
                            {
                                AutoSizeAxes = Axes.Both,
                                Direction = FillDirection.Vertical,
                                Spacing = new osuTK.Vector2(0, 12),
                                Children = new Drawable[]
                                {
                                    current = new SpriteText { Font = OffbeatFont.Sans(OffbeatFont.LEAD), Colour = OffbeatColours.PAPER },
                                    startNext = new OffbeatButton("Start", () => StartNext(), primary: true),
                                },
                            },
                            new FillFlowContainer
                            {
                                RelativeSizeAxes = Axes.X,
                                AutoSizeAxes = Axes.Y,
                                Direction = FillDirection.Vertical,
                                Spacing = new osuTK.Vector2(0, 12),
                                Children = new Drawable[]
                                {
                                    new SpriteText { Text = "Plans", Font = OffbeatFont.Sans(OffbeatFont.LABEL), Colour = OffbeatColours.MUTED },
                                    planList = new FillFlowContainer { Width = Paragraph.MEASURE, AutoSizeAxes = Axes.Y, Direction = FillDirection.Vertical },
                                    new OffbeatButton("New plan", () => OpenEditor(null)),
                                },
                            },
                            details = new FillFlowContainer { RelativeSizeAxes = Axes.X, AutoSizeAxes = Axes.Y, Direction = FillDirection.Vertical, Spacing = new osuTK.Vector2(0, 24) },
                            message = new SpriteText { Font = OffbeatFont.Sans(OffbeatFont.BODY), Colour = OffbeatColours.MUTED },
                            new FillFlowContainer
                            {
                                AutoSizeAxes = Axes.Both,
                                Direction = FillDirection.Vertical,
                                Spacing = new osuTK.Vector2(0, 8),
                                Children = new Drawable[]
                                {
                                    new SpriteText { Text = "Import a plan", Font = OffbeatFont.Sans(OffbeatFont.LABEL), Colour = OffbeatColours.MUTED },
                                    new FillFlowContainer
                                    {
                                        AutoSizeAxes = Axes.Both,
                                        Direction = FillDirection.Horizontal,
                                        Spacing = new osuTK.Vector2(8, 0),
                                        Children = new Drawable[]
                                        {
                                            importCode = new OffbeatTextBox
                                            {
                                                Width = 420,
                                                PlaceholderText = "A share code, or a published code like ABCD-2345",
                                            },
                                            new OffbeatButton("Import", () => Import(importCode.Text)),
                                        },
                                    },
                                },
                            },
                            reminderSettings(),
                        },
                    },
                    running = new Container { RelativeSizeAxes = Axes.X, AutoSizeAxes = Axes.Y },
                    editing = new Container { RelativeSizeAxes = Axes.X, AutoSizeAxes = Axes.Y },
                },
            };

            refresh();
        }

        protected override void LoadComplete()
        {
            base.LoadComplete();

            // Before anything's saved: what's already earned isn't news (only matters the very first time).
            new Progress.AchievementTracker(database, runs, profiles, plans).Prime();
        }

        private Drawable reminderSettings()
        {
            if (reminders?.Tray == null)
                return Empty();

            var hours = new[] { (-1, "Off") }.Concat(ReminderSchedule.HOURS.Select(h => (h, $"{h.ToString("00", CultureInfo.InvariantCulture)}:00"))).ToList();
            ReminderHour = new Choice<int>(hours, reminders.Hour ?? -1);
            ReminderHour.Changed += h => reminders.Hour = h < 0 ? null : h;

            KeepInTray = new Choice<bool>(new[] { (false, "Quit"), (true, "Keep running in the tray") }, reminders.KeepInTray);
            KeepInTray.Changed += keep => reminders.KeepInTray = keep;

            return new FillFlowContainer
            {
                RelativeSizeAxes = Axes.X,
                AutoSizeAxes = Axes.Y,
                Direction = FillDirection.Vertical,
                Spacing = new osuTK.Vector2(0, 12),
                Margin = new MarginPadding { Top = 16 },
                Children = new Drawable[]
                {
                    new SpriteText { Text = "Daily reminder", Font = OffbeatFont.Sans(OffbeatFont.LABEL), Colour = OffbeatColours.MUTED },
                    ReminderHour,
                    new SpriteText { Text = "When you close Offbeat", Font = OffbeatFont.Sans(OffbeatFont.LABEL), Colour = OffbeatColours.MUTED },
                    KeepInTray,
                    new TextFlowContainer(t =>
                    {
                        t.Font = OffbeatFont.Sans(OffbeatFont.BODY);
                        t.Colour = OffbeatColours.MUTED;
                    })
                    {
                        Width = Paragraph.MEASURE,
                        LineSpacing = Paragraph.LINE_SPACING,
                        AutoSizeAxes = Axes.Y,
                        Text = "If you haven't played by then, you get a notification. That needs Offbeat running, so keep it in the tray.",
                    },
                },
            };
        }

        /// <summary>Shows a plan's details.</summary>
        public void Select(PlanEntry entry)
        {
            Selected = entry ?? throw new ArgumentNullException(nameof(entry));
            details.Clear();

            var plan = entry.Plan;
            int next = plans?.NextSession(entry.Key) ?? 0;
            bool following = plans?.ActiveKey == entry.Key;

            foreach (var (key, row) in planRows)
                row.Selected = key == entry.Key;

            var actions = new FillFlowContainer
            {
                AutoSizeAxes = Axes.Both,
                Direction = FillDirection.Horizontal,
                Spacing = new osuTK.Vector2(8, 0),
            };
            details.Add(group(
                new SpriteText { Text = plan.Name, Font = OffbeatFont.Sans(OffbeatFont.LEAD, FontWeight.Medium), Colour = OffbeatColours.PAPER },
                new Paragraph
                {
                    Text = $"{plan.Description} {plan.Sessions.Count} sessions."
                           + (next > 0 ? $" You've done {Math.Min(next, plan.Sessions.Count)}." : string.Empty),
                },
                actions.With(a => a.Margin = new MarginPadding { Top = 4 })));
            if (!following)
                actions.Add(new OffbeatButton("Follow this plan", () => Follow(entry), primary: true));
            actions.Add(new OffbeatButton(entry.IsStarter ? "Copy and change it" : "Change it", () => OpenEditor(entry)));
            if (!entry.IsStarter)
                actions.Add(new OffbeatButton("Delete it", () => delete(entry)));
            actions.Add(new OffbeatButton("Copy share code", () => CopyShareCode(entry)));
            if (account?.State.Value == AccountState.SignedIn)
                actions.Add(new OffbeatButton("Publish", () => Publish(entry)));
            if (next > 0)
                actions.Add(new OffbeatButton("Start it again", () => restart(entry)));

            bool canOverload = plans != null && CanAdjustTempo(plan);
            if (canOverload && plans != null)
            {
                var overload = new Choice<bool>(new[] { (false, "Off"), (true, "On") }, plans.Overloads(entry.Key));
                overload.Changed += on =>
                {
                    plans.SetOverloads(entry.Key, on);
                    Select(entry);
                };
                Overload = overload;
                details.Add(group(
                    Field.Row("Adjust the tempo", overload),
                    new Paragraph
                    {
                        Text = $"Meet every target and the next session is {Core.Training.Overload.STEP_BPM} BPM faster; miss one twice running and it's "
                               + $"{Core.Training.Overload.STEP_BPM} BPM slower, up to {Core.Training.Overload.MAX_BPM} either way. Speed tests and ladders don't change. "
                               + "Editing the plan's sessions starts this over.",
                    }));
            }
            else
            {
                Overload = null;
            }

            int adjustment = canOverload ? plans!.TempoAdjustment(entry.Key) : 0;

            if (next < plan.Sessions.Count)
            {
                var session = Core.Training.Overload.Shift(plan.Sessions[next], adjustment);
                var sessionGroup = group();
                details.Add(sessionGroup);

                if (!session.Equals(plan.Sessions[next]))
                {
                    sessionGroup.Add(new SpriteText
                    {
                        Text = $"Tempo {(adjustment > 0 ? "+" : "−")}{Math.Abs(adjustment).ToString(CultureInfo.InvariantCulture)} BPM from how your sessions have gone",
                        Font = OffbeatFont.Sans(OffbeatFont.BODY),
                        Colour = OffbeatColours.SIGNAL,
                    });
                }

                sessionGroup.Add(new SpriteText { Text = $"Next: {session.Name}", Font = OffbeatFont.Sans(OffbeatFont.LABEL), Colour = OffbeatColours.MUTED });
                foreach (var item in session.Items)
                {
                    sessionGroup.Add(new SpriteText
                    {
                        Text = $"{item.Drill.Describe()} × {item.Sets}" + (item.Target is PlanTarget t ? $" · {t.Describe()}" : string.Empty),
                        Font = OffbeatFont.Sans(OffbeatFont.BODY),
                        Colour = OffbeatColours.PAPER,
                    });
                }
            }
        }

        /// <summary>Copies the plan's share code (the whole plan, to paste anywhere).</summary>
        public void CopyShareCode(PlanEntry entry)
        {
            if (clipboard == null)
            {
                message.Text = "The clipboard isn't available.";
                return;
            }

            clipboard.SetText(PlanShare.Encode(entry.Plan));
            message.Text = "Share code copied. Paste it into Import a plan on another Offbeat.";
        }

        /// <summary>Publishes the plan to the server, giving a short code anyone can import it with.</summary>
        public void Publish(PlanEntry entry)
        {
            if (account?.Server is not Uri server || account.SessionToken is not string session)
            {
                message.Text = "Sign in to publish plans.";
                return;
            }

            // One at a time: a second click mustn't publish twice, or lose the first's code by cancelling it.
            if (publishing != null)
                return;

            publishing = new CancellationTokenSource();
            var token = publishing.Token;
            message.Text = "Publishing…";
            _ = Task.Run(async () =>
            {
                try
                {
                    using var client = Api(server);
                    var published = await client.PublishPlanAsync(session, entry.Plan, token).ConfigureAwait(false);
                    Schedule(() =>
                    {
                        if (token.IsCancellationRequested)
                            return;
                        publishing = null;
                        string code = Pretty(published.Code);
                        clipboard?.SetText(code);
                        message.Text = $"Published as {code} (copied). Anyone can import it with that code.";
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
                        publishing = null;
                        message.Text = "Couldn't publish: " + e.Message;
                    });
                }
            }, CancellationToken.None);
        }

        /// <summary>Imports a plan from a share code, or a published code (fetched from the server), as one of your own.</summary>
        public void Import(string text)
        {
            text = text?.Trim() ?? string.Empty;
            if (text.Length == 0)
            {
                message.Text = "Paste a share code or a published code first.";
                return;
            }

            if (PlanShare.IsPublishedCode(text, out string code))
            {
                if (account?.Server is not Uri server)
                {
                    message.Text = "Published codes come from the Offbeat server: set one up under Account.";
                    return;
                }

                importing?.Cancel();
                importing = new CancellationTokenSource();
                var token = importing.Token;
                message.Text = "Fetching…";
                _ = Task.Run(async () =>
                {
                    try
                    {
                        using var client = Api(server);
                        var shared = await client.SharedPlanAsync(code, token).ConfigureAwait(false);
                        var plan = shared.ReadPlan();
                        Schedule(() =>
                        {
                            if (!token.IsCancellationRequested)
                                keepImported(plan, $" (by {shared.Author})");
                        });
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested)
                    {
                    }
                    catch (Exception e) when (e is OnlineException or FormatException)
                    {
                        Schedule(() =>
                        {
                            if (!token.IsCancellationRequested)
                                message.Text = (e is FormatException ? "That plan can't be used here: " : "Couldn't fetch it: ") + e.Message;
                        });
                    }
                }, CancellationToken.None);
                return;
            }

            try
            {
                keepImported(PlanShare.Decode(text), string.Empty);
            }
            catch (FormatException e)
            {
                message.Text = e.Message;
            }
        }

        /// <summary>A published code as shown: ABCD-2345.</summary>
        public static string Pretty(string code) => code.Length == PlanShare.PUBLISHED_LENGTH ? code[..4] + "-" + code[4..] : code;

        /// <summary>A name for an imported plan that isn't taken: "Name", else "Name (2)", "Name (3)"…</summary>
        public static string FreeName(string name, Func<string, bool> taken)
        {
            if (!taken(name))
                return name;

            for (int n = 2; ; n++)
            {
                string suffix = $" ({n.ToString(CultureInfo.InvariantCulture)})";
                string candidate = name[..Math.Min(name.Length, 60 - suffix.Length)] + suffix;
                if (!taken(candidate))
                    return candidate;
            }
        }

        private void keepImported(TrainingPlan plan, string from)
        {
            if (plans?.IsAvailable != true)
            {
                message.Text = "Plans can't be saved this session.";
                return;
            }

            var names = plans.All().Select(p => p.Plan.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var named = plan with { Name = FreeName(plan.Name, names.Contains) };

            try
            {
                var saved = plans.Save(named);
                importCode.Text = string.Empty;
                Selected = saved;
                refresh();
                message.Text = $"Imported {named.Name}{from}.";
            }
            catch (Exception e) when (e is ArgumentException or Microsoft.Data.Sqlite.SqliteException or InvalidOperationException)
            {
                Logger.Error(e, "Couldn't import a plan.");
                message.Text = "Couldn't save the imported plan.";
            }
        }

        /// <summary>Whether a plan has targets on drills whose tempo can move: only then is adjusting offered.</summary>
        public static bool CanAdjustTempo(TrainingPlan plan) =>
            plan.Sessions.Any(s => s.Items.Any(i => i.Target != null && Core.Training.Overload.CanShift(i.Drill)));

        /// <summary>Makes <paramref name="entry"/> the plan being followed.</summary>
        public void Follow(PlanEntry entry)
        {
            if (plans == null)
                return;
            plans.ActiveKey = entry.Key;
            Selected = entry;
            refresh();
        }

        /// <summary>Plays the followed plan's next session.</summary>
        public void StartNext()
        {
            if (plans?.Active is not PlanEntry active)
                return;

            int index = plans.NextSession(active.Key);
            if (index >= active.Plan.Sessions.Count)
                return;

            var session = Core.Training.Overload.Shift(active.Plan.Sessions[index], CanAdjustTempo(active.Plan) ? plans.TempoAdjustment(active.Key) : 0);
            var runner = new SessionRunner(session, PlayerSetup.For(profiles, output));
            runner.Finished += (met, targets, complete) => sessionOver(active, index, met, targets, complete, runner.StoppedByPlayer);
            Runner = runner;
            running.Child = runner;
            presence?.Training(active.Plan.Name, $"Session {(index + 1).ToString(CultureInfo.InvariantCulture)} of {active.Plan.Sessions.Count.ToString(CultureInfo.InvariantCulture)}");
            browse.FadeOut(TRANSITION_MS);
            running.FadeIn(TRANSITION_MS);
            Scroll.ScrollToStart(false);
        }

        /// <summary>Opens the editor on <paramref name="entry"/> (a copy, for a starter plan), or a blank plan.</summary>
        public void OpenEditor(PlanEntry? entry)
        {
            var editor = new PlanEditor(entry?.IsStarter == true ? entry.Plan with { Name = entry.Plan.Name + " (mine)" } : entry?.Plan);
            editor.Saved += plan => save(plan, entry?.IsStarter == false ? entry : null);
            editor.Cancelled += closeEditor;
            Editor = editor;
            editing.Child = editor;
            browse.FadeOut(TRANSITION_MS);
            editing.FadeIn(TRANSITION_MS);
            Scroll.ScrollToStart(false);
        }

        private void save(TrainingPlan plan, PlanEntry? replacing)
        {
            if (plans == null)
            {
                Editor?.ShowProblem("Plans can't be saved this session.");
                return;
            }

            try
            {
                var saved = plans.Save(plan, replacing?.Id);

                // Progress is "sessions done so far": if the sessions it counted changed it no longer lines up, so start
                // again. Sessions added at the end don't disturb it.
                if (replacing != null && !plan.Sessions.Take(replacing.Plan.Sessions.Count).SequenceEqual(replacing.Plan.Sessions))
                {
                    try
                    {
                        plans.Restart(saved.Key);
                    }
                    catch (Exception e) when (e is Microsoft.Data.Sqlite.SqliteException or InvalidOperationException)
                    {
                        Logger.Error(e, "Saved a plan but couldn't restart its progress.");
                    }
                }

                closeEditor();
                refresh();
                Select(plans.Find(saved.Key) ?? saved);
            }
            catch (ArgumentException e)
            {
                Editor?.ShowProblem(e.Message.Split(" (Parameter")[0]);
            }
            catch (Exception e) when (e is Microsoft.Data.Sqlite.SqliteException or InvalidOperationException)
            {
                Logger.Error(e, "Couldn't save a plan.");
                Editor?.ShowProblem("Couldn't save the plan.");
            }
        }

        private void closeEditor()
        {
            editing.FadeOut(TRANSITION_MS).OnComplete(e => e.Clear());
            Editor = null;
            browse.FadeIn(TRANSITION_MS);
        }

        private void sessionOver(PlanEntry plan, int index, int met, int targets, bool complete, bool stopped)
        {
            running.FadeOut(TRANSITION_MS).OnComplete(r => r.Clear());
            Runner = null;
            presence?.Stopped();
            browse.FadeIn(TRANSITION_MS);

            if (complete)
            {
                try
                {
                    plans?.RecordSession(plan.Key, index, met, targets);
                }
                catch (Exception e) when (e is Microsoft.Data.Sqlite.SqliteException or InvalidOperationException)
                {
                    Logger.Error(e, "Couldn't record a session.");
                }
            }

            refresh();
            message.Text = stopped ? "Session stopped. It'll be waiting next time."
                : !complete
                ? "Session not counted: it needs a finished run of every drill. It'll be waiting next time."
                : targets == 0 ? "Session done." : $"Session done: {met} of {targets} targets met.";

            if (complete)
            {
                // A plan finished, or anything earned in the session: worked out off the update thread.
                var tracker = new Progress.AchievementTracker(database, runs, profiles, plans);
                Task.Run(tracker.TakeNew).ContinueWith(t => Schedule(() =>
                {
                    if (!t.IsCompletedSuccessfully)
                        Logger.Error(t.Exception, "Couldn't check achievements.");
                    else if (t.Result.Count > 0)
                        message.Text += " Achievement" + (t.Result.Count > 1 ? "s" : string.Empty) + ": " + string.Join(", ", t.Result.Select(a => a.Achievement.Title)) + ".";
                }), TaskScheduler.Default);
            }
        }

        private void delete(PlanEntry entry)
        {
            plans?.Delete(entry);
            Selected = null;
            refresh();
        }

        private void restart(PlanEntry entry)
        {
            plans?.Restart(entry.Key);
            refresh();
        }

        private void refresh()
        {
            message.Text = string.Empty;
            var all = plans?.All() ?? StarterPlans.ALL.Select(p => new PlanEntry("starter:" + p.Name, p, null)).ToList();

            planList.Clear();
            planRows.Clear();
            foreach (var entry in all)
            {
                var chosen = entry;
                var row = new ListRow(entry.Key == plans?.ActiveKey ? $"{entry.Plan.Name} · following" : entry.Plan.Name, () => Select(chosen));
                planRows[entry.Key] = row;
                planList.Add(row);
            }

            if (plans?.Active is PlanEntry active)
            {
                int next = plans.NextSession(active.Key);
                bool finished = next >= active.Plan.Sessions.Count;
                current.Text = finished
                    ? $"You've finished {active.Plan.Name}. Start it again, or pick another."
                    : $"Following {active.Plan.Name}: session {(next + 1).ToString(CultureInfo.InvariantCulture)} of {active.Plan.Sessions.Count}, {active.Plan.Sessions[next].Name}.";
                startNext.Text = $"Start session {(next + 1).ToString(CultureInfo.InvariantCulture)}";
                startNext.Alpha = finished ? 0 : 1;
                Select(Selected is PlanEntry s && all.Any(e => e.Key == s.Key) ? all.First(e => e.Key == s.Key) : active);
            }
            else
            {
                current.Text = plans == null ? "Plans can't be saved this session." : "Pick a plan to follow.";
                startNext.Alpha = 0;
                Select(Selected is PlanEntry s && all.Any(e => e.Key == s.Key) ? all.First(e => e.Key == s.Key) : all[0]);
            }
        }

        public override bool OnExiting(ScreenExitEvent e)
        {
            Runner?.Player?.Stop();
            shell?.InputLocked = false;
            importing?.Cancel();
            publishing?.Cancel();
            return base.OnExiting(e);
        }
    }
}
