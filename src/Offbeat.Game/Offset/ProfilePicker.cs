using System;
using System.Linq;
using Offbeat.Game.Graphics;
using Offbeat.Game.Store;
using osu.Framework.Allocation;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Graphics.Sprites;
using osu.Framework.Graphics.UserInterface;
using osu.Framework.Logging;

namespace Offbeat.Game.Offset
{
    /// <summary>
    /// Choose which hardware profile an offset test is for, or make a new one. Offsets differ between setups, so each
    /// profile keeps its own.
    /// </summary>
    public partial class ProfilePicker : CompositeDrawable
    {
        [Resolved]
        private ProfileStore store { get; set; } = null!;

        private Container choices = null!;
        private FillFlowContainer creating = null!;
        private ProfileNameBox nameBox = null!;
        private SpriteText error = null!;
        private OffbeatButton newProfile = null!;

        /// <summary>Raised when the current profile changes.</summary>
        public event Action<HardwareProfile>? Changed;

        public HardwareProfile? Current { get; private set; }

        [BackgroundDependencyLoader]
        private void load()
        {
            AutoSizeAxes = Axes.Both;

            InternalChild = new FillFlowContainer
            {
                AutoSizeAxes = Axes.Both,
                Direction = FillDirection.Vertical,
                Spacing = new osuTK.Vector2(0, 12),
                Children = new Drawable[]
                {
                    new FillFlowContainer
                    {
                        AutoSizeAxes = Axes.Both,
                        Direction = FillDirection.Horizontal,
                        Spacing = new osuTK.Vector2(24, 0),
                        Children = new Drawable[]
                        {
                            choices = new Container { AutoSizeAxes = Axes.Both },
                            newProfile = new OffbeatButton("New profile", showCreate) { Anchor = Anchor.TopLeft, Y = -8 },
                        },
                    },
                    creating = new FillFlowContainer
                    {
                        AutoSizeAxes = Axes.Both,
                        Direction = FillDirection.Horizontal,
                        Spacing = new osuTK.Vector2(16, 0),
                        Alpha = 0,
                        Children = new Drawable[]
                        {
                            nameBox = new ProfileNameBox { Width = 280, Height = 36, PlaceholderText = "e.g. Desk keyboard + headphones" },
                            new OffbeatButton("Save", create),
                            new OffbeatButton("Cancel", hideCreate),
                        },
                    },
                    error = new SpriteText { Font = OffbeatFont.Sans(OffbeatFont.BODY), Colour = OffbeatColours.HIT_50 },
                },
            };

            if (!store.IsAvailable)
            {
                unavailable("Profiles aren't available: progress isn't being saved this session.");
            }
            else
            {
                try
                {
                    Current = store.Current();
                    rebuild();

                    if (store.IsTemporary)
                        error.Text = "Profiles and results are kept for this session only: the database couldn't be opened.";
                }
                catch (Exception e) when (isStorageError(e))
                {
                    Logger.Error(e, "Couldn't read hardware profiles.");
                    unavailable("Couldn't read your profiles. Is Offbeat open twice?");
                }
            }

            nameBox.OnCommit += (_, _) => create();
        }

        private void unavailable(string message)
        {
            error.Text = message;
            newProfile.Hide();
        }

        private static bool isStorageError(Exception e) =>
            e is Microsoft.Data.Sqlite.SqliteException or InvalidOperationException or ArgumentException;

        private void rebuild()
        {
            var profiles = store.Profiles();
            var choice = new Choice<long>(profiles.Select(p => (p.Id, p.Name)), Current!.Id);
            choice.Changed += id =>
            {
                var picked = profiles.Single(p => p.Id == id);
                if (picked.Id == Current?.Id)
                    return;

                Current = picked;

                try
                {
                    store.SetCurrent(picked);
                }
                catch (Exception e) when (isStorageError(e))
                {
                    // Still used for this session; it just won't be remembered.
                    Logger.Error(e, "Couldn't remember the chosen profile.");
                }

                Changed?.Invoke(picked);
            };

            choices.Child = choice;
        }

        private void showCreate()
        {
            error.Text = string.Empty;
            nameBox.Text = string.Empty;
            creating.FadeIn(80);
            Schedule(() => GetContainingFocusManager()?.ChangeFocus(nameBox));
        }

        private void hideCreate() => creating.FadeOut(80);

        /// <summary>Creates a profile from the name box and makes it current. Public for tests.</summary>
        public void Create(string name)
        {
            nameBox.Text = name;
            create();
        }

        private void create()
        {
            try
            {
                var profile = store.Create(nameBox.Text);
                store.SetCurrent(profile);
                Current = profile;
                hideCreate();
                rebuild();
                error.Text = string.Empty;
                Changed?.Invoke(profile);
            }
            catch (ArgumentException e)
            {
                error.Text = e.Message.Split(" (Parameter")[0];
            }
            catch (Exception e) when (isStorageError(e))
            {
                Logger.Error(e, "Couldn't create a profile.");
                error.Text = "Couldn't save the new profile.";
            }
        }

        /// <summary>A plain text box in the house style: surface fill, hairline border, sans text.</summary>
        private partial class ProfileNameBox : BasicTextBox
        {
            public ProfileNameBox()
            {
                BackgroundUnfocused = OffbeatColours.SURFACE;
                BackgroundFocused = OffbeatColours.SURFACE;
                BackgroundCommit = OffbeatColours.SURFACE;
                Masking = true;
                BorderThickness = 1;
                BorderColour = OffbeatColours.RULE;
                CornerRadius = 2;
            }

            protected override SpriteText CreatePlaceholder() => new SpriteText
            {
                Font = OffbeatFont.Sans(OffbeatFont.BODY),
                Colour = OffbeatColours.MUTED,
                Anchor = Anchor.CentreLeft,
                Origin = Anchor.CentreLeft,
                X = 8,
            };

            protected override Drawable GetDrawableCharacter(char c) => new SpriteText
            {
                Text = c.ToString(),
                Font = OffbeatFont.Sans(OffbeatFont.BODY),
                Colour = OffbeatColours.PAPER,
            };
        }
    }
}
