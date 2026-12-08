using System.Globalization;
using Offbeat.Game.Graphics;
using osu.Framework.Allocation;
using osu.Framework.Bindables;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Graphics.Sprites;

namespace Offbeat.Game.Updates
{
    /// <summary>The Home screen's update line: whether there's a new version, and the buttons to get it.</summary>
    public partial class UpdatePanel : CompositeDrawable
    {
        [Resolved(CanBeNull = true)]
        private UpdateChecker? updates { get; set; }

        private SpriteText status = null!;

        // Bound to the checker's, so they're unbound when this panel goes (the checker outlives every Home screen).
        private readonly Bindable<UpdateState> state = new Bindable<UpdateState>();
        private readonly BindableDouble progress = new BindableDouble();
        private FillFlowContainer actions = null!;

        /// <summary>What it says (for tests).</summary>
        public string Status => status.Text.ToString();

        [BackgroundDependencyLoader]
        private void load()
        {
            AutoSizeAxes = Axes.Both;
            InternalChild = new FillFlowContainer
            {
                AutoSizeAxes = Axes.Both,
                Direction = FillDirection.Vertical,
                Spacing = new osuTK.Vector2(0, 8),
                Children = new Drawable[]
                {
                    status = new SpriteText { Font = OffbeatFont.Sans(OffbeatFont.BODY), Colour = OffbeatColours.MUTED },
                    actions = new FillFlowContainer
                    {
                        AutoSizeAxes = Axes.Both,
                        Direction = FillDirection.Horizontal,
                        Spacing = new osuTK.Vector2(16, 0),
                        Margin = new MarginPadding { Left = -16 },
                    },
                },
            };

            if (updates == null || updates.IsDevelopmentBuild)
            {
                Alpha = 0;
                return;
            }

            state.BindTo(updates.State);
            progress.BindTo(updates.Progress);
            state.BindValueChanged(_ => show(), true);
            progress.BindValueChanged(_ =>
            {
                if (state.Value == UpdateState.Downloading)
                    show();
            });
        }

        private void show()
        {
            var u = updates!;
            string version = u.Available?.Version.ToString() ?? string.Empty;
            actions.Clear();

            switch (u.State.Value)
            {
                case UpdateState.Available:
                    status.Text = $"Offbeat {version} is out (you have {u.Current}).";
                    if (u.Installer != null)
                        actions.Add(new OffbeatButton("Update", u.Download, primary: true));
                    break;

                case UpdateState.Downloading:
                    status.Text = $"Downloading {version}: {(u.Progress.Value * 100).ToString("0", CultureInfo.InvariantCulture)}%";
                    break;

                case UpdateState.Ready:
                    status.Text = $"Offbeat {version} is ready.";
                    actions.Add(new OffbeatButton("Restart to update", u.Restart, primary: true));
                    break;

                case UpdateState.Checking:
                    status.Text = "Checking for updates…";
                    break;

                case UpdateState.Failed:
                    status.Text = u.Problem ?? "The update didn't work.";
                    actions.Add(new OffbeatButton("Try again", () =>
                    {
                        if (u.Available != null)
                            u.Download();
                        else
                            u.Check();
                    }));
                    break;

                default:
                    status.Text = u.State.Value == UpdateState.UpToDate ? $"Offbeat {u.Current} is up to date." : $"Offbeat {u.Current}.";
                    actions.Add(new OffbeatButton("Check for updates", u.Check));
                    actions.Add(new OffbeatButton(u.Automatic ? "Stop checking daily" : "Check daily", () =>
                    {
                        u.Automatic = !u.Automatic;
                        show();
                    }));
                    break;
            }
        }
    }
}
