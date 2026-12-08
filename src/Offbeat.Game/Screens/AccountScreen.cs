using Offbeat.Game.Graphics;
using Offbeat.Game.Online;
using osu.Framework.Allocation;
using osu.Framework.Bindables;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Graphics.Sprites;

namespace Offbeat.Game.Screens
{
    /// <summary>
    /// Signing in with osu!, for leaderboards. Everything else works without an account, and nothing is sent anywhere
    /// unless you sign in.
    /// </summary>
    public partial class AccountScreen : OffbeatScreen
    {
        public override string Title => "Account";

        [Resolved]
        private Account account { get; set; } = null!;

        private readonly Bindable<AccountState> state = new Bindable<AccountState>();
        private readonly Bindable<string> message = new Bindable<string>(string.Empty);

        [Resolved(CanBeNull = true)]
        private Presence.RichPresence? presence { get; set; }

        /// <summary>The Discord choice, shown when Discord can be told (for tests).</summary>
        public Choice<bool>? Discord { get; private set; }

        private OffbeatTextBox server = null!;
        private SpriteText status = null!, messageText = null!, serverMessage = null!;
        private OffbeatButton signIn = null!, cancel = null!, signOut = null!;

        [BackgroundDependencyLoader]
        private void load()
        {
            Body.Child = new FillFlowContainer
            {
                RelativeSizeAxes = Axes.X,
                AutoSizeAxes = Axes.Y,
                Direction = FillDirection.Vertical,
                Spacing = new osuTK.Vector2(0, 28),
                Children = new Drawable[]
                {
                    new TextFlowContainer(t =>
                    {
                        t.Font = OffbeatFont.Sans(OffbeatFont.LEAD);
                        t.Colour = OffbeatColours.MUTED;
                    })
                    {
                        Width = 720,
                        AutoSizeAxes = Axes.Y,
                        Text = "Sign in with osu! to put your drills on the leaderboards. Everything else works without an account, "
                               + "and nothing about you is sent anywhere unless you sign in. (Offbeat does ask GitHub once a day whether "
                               + "there's a new version; that can be turned off on the Home screen.)",
                    },
                    new FillFlowContainer
                    {
                        AutoSizeAxes = Axes.Both,
                        Direction = FillDirection.Vertical,
                        Spacing = new osuTK.Vector2(0, 8),
                        Children = new Drawable[]
                        {
                            new SpriteText { Text = "Server", Font = OffbeatFont.Sans(OffbeatFont.LABEL), Colour = OffbeatColours.MUTED },
                            new FillFlowContainer
                            {
                                AutoSizeAxes = Axes.Both,
                                Direction = FillDirection.Horizontal,
                                Spacing = new osuTK.Vector2(12, 0),
                                Children = new Drawable[]
                                {
                                    server = new OffbeatTextBox { Width = 360, Height = 32, PlaceholderText = "https://…" },
                                    new OffbeatButton("Save", saveServer),
                                },
                            },
                            serverMessage = new SpriteText { Font = OffbeatFont.Sans(OffbeatFont.BODY), Colour = OffbeatColours.HIT_50 },
                        },
                    },
                    status = new SpriteText { Font = OffbeatFont.Sans(OffbeatFont.LEAD), Colour = OffbeatColours.PAPER },
                    new FillFlowContainer
                    {
                        AutoSizeAxes = Axes.Both,
                        Direction = FillDirection.Horizontal,
                        Spacing = new osuTK.Vector2(16, 0),
                        Margin = new MarginPadding { Left = -16 },
                        Children = new Drawable[]
                        {
                            signIn = new OffbeatButton("Sign in with osu!", () => account.SignIn(), primary: true),
                            cancel = new OffbeatButton("Cancel", () => account.CancelSignIn()),
                            signOut = new OffbeatButton("Sign out", () => account.SignOut()),
                        },
                    },
                    messageText = new SpriteText { Font = OffbeatFont.Sans(OffbeatFont.BODY), Colour = OffbeatColours.MUTED },
                    discordSettings(),
                },
            };

            server.Text = account.Server?.ToString() ?? string.Empty;
            server.OnCommit += (_, _) => saveServer();

            state.BindTo(account.State);
            message.BindTo(account.Message);
            state.BindValueChanged(_ => show(), true);
            message.BindValueChanged(m => messageText.Text = m.NewValue, true);
        }

        private Drawable discordSettings()
        {
            if (presence?.Sink == null)
                return Empty();

            Discord = new Choice<bool>(new[] { (false, "Off"), (true, "On") }, presence.Enabled);
            Discord.Changed += on => presence.Enabled = on;

            return new FillFlowContainer
            {
                AutoSizeAxes = Axes.Both,
                Direction = FillDirection.Vertical,
                Spacing = new osuTK.Vector2(0, 8),
                Margin = new MarginPadding { Top = 20 },
                Children = new Drawable[]
                {
                    new SpriteText { Text = "Show what you're training on Discord", Font = OffbeatFont.Sans(OffbeatFont.LABEL), Colour = OffbeatColours.MUTED },
                    Discord,
                    new SpriteText
                    {
                        Text = "On your Discord profile while Discord is running: the drill (\"Training: Stream · 200 BPM\") or plan you're on, and for how long.",
                        Font = OffbeatFont.Sans(OffbeatFont.BODY),
                        Colour = OffbeatColours.MUTED,
                    },
                },
            };
        }

        private void saveServer()
        {
            serverMessage.Text = account.SetServer(server.Text) ?? string.Empty;
            show();
        }

        private void show()
        {
            switch (state.Value)
            {
                case AccountState.SignedIn:
                    status.Text = account.Username is string name ? $"Signed in as {name}." : "Signed in.";
                    break;

                case AccountState.SigningIn:
                    status.Text = "Signing in…";
                    break;

                default:
                    status.Text = account.Server == null ? "Not signed in. Set the server first." : "Not signed in.";
                    break;
            }

            signIn.Alpha = state.Value == AccountState.SignedOut && account.Server != null ? 1 : 0;
            cancel.Alpha = state.Value == AccountState.SigningIn ? 1 : 0;
            signOut.Alpha = state.Value == AccountState.SignedIn ? 1 : 0;
        }

        protected override void Update()
        {
            base.Update();

            // The name can arrive after the state (checked with the server in the background).
            if (state.Value == AccountState.SignedIn && account.Username is string name && !status.Text.ToString().Contains(name, System.StringComparison.Ordinal))
                show();
        }
    }
}
