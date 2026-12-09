using System;
using System.Collections.Generic;
using System.Linq;
using Offbeat.Game.Graphics;
using Offbeat.Game.Screens;
using osu.Framework.Allocation;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Graphics.Shapes;
using osu.Framework.Input.Events;
using osu.Framework.Screens;

namespace Offbeat.Game.Shell
{
    /// <summary>
    /// The app's frame: navigation rail on the left, the current screen on the right. Picking a rail item replaces
    /// the current top-level screen (the stack never grows from navigation).
    /// </summary>
    /// <remarks>
    /// A screen that is still loading can't be exited cleanly (the framework keeps it on the stack and cancels any push
    /// on top of it), so navigation requested meanwhile is remembered and applied once the screen has entered. Only the
    /// latest request counts.
    /// </remarks>
    public partial class OffbeatShell : CompositeDrawable
    {
        private readonly List<Func<OffbeatScreen>> destinations = new List<Func<OffbeatScreen>>();
        private readonly ScreenStack stack;
        private int current = -1;
        private int? pending;
        private readonly InputBlocker blocker;

        public OffbeatShell()
        {
            RelativeSizeAxes = Axes.Both;

            InternalChildren = new Drawable[]
            {
                new Box { RelativeSizeAxes = Axes.Both, Colour = OffbeatColours.INK },
                Rail = new NavigationRail(),
                new Container
                {
                    RelativeSizeAxes = Axes.Both,
                    Padding = new MarginPadding { Left = NavigationRail.WIDTH },
                    Child = stack = new ScreenStack { RelativeSizeAxes = Axes.Both },
                },
                blocker = new InputBlocker(),
            };

            Rail.Selected += Navigate;
            stack.ScreenPushed += (_, _) => applyPending();

            // A screen that exits by itself leaves nothing current: forget it, so it can be opened again.
            stack.ScreenExited += (_, next) =>
            {
                if (next == null)
                    current = -1;
            };
        }

        public NavigationRail Rail { get; }

        /// <summary>
        /// Blocks all clicks and hovers across the app (rail included). Used while a test runs, when mouse buttons are taps:
        /// a tap must never press a button or navigate away.
        /// </summary>
        public bool InputLocked
        {
            get => blocker.Active;
            set => blocker.Active = value;
        }

        protected override IReadOnlyDependencyContainer CreateChildDependencies(IReadOnlyDependencyContainer parent)
        {
            var dependencies = new DependencyContainer(base.CreateChildDependencies(parent));
            dependencies.Cache(this);
            return dependencies;
        }

        public OffbeatScreen? CurrentScreen => stack.CurrentScreen as OffbeatScreen;

        /// <summary>Adds a rail destination. <paramref name="create"/> makes a fresh screen each time it's opened.</summary>
        /// <param name="title">Its name in the rail.</param>
        /// <param name="create">Makes the screen.</param>
        /// <param name="startsGroup">Whether the rail sets it apart from the destinations before it.</param>
        public void AddDestination(string title, Func<OffbeatScreen> create, bool startsGroup = false)
        {
            destinations.Add(create);
            Rail.Add(title, startsGroup);
        }

        /// <summary>Goes to the destination called <paramref name="title"/>, if there is one.</summary>
        public void NavigateTo(string title)
        {
            int index = Rail.Items.ToList().FindIndex(i => string.Equals(i.Title, title, StringComparison.OrdinalIgnoreCase));
            if (index >= 0)
                Navigate(index);
        }

        public void Navigate(int index)
        {
            if (index < 0 || index >= destinations.Count)
                return;

            Rail.SetCurrent(index);

            if (stack.CurrentScreen is Drawable screen && !screen.IsLoaded)
            {
                // Still loading: apply once it has entered.
                pending = index;
                return;
            }

            show(index);
        }

        protected override void Update()
        {
            base.Update();
            applyPending();
        }

        private void applyPending()
        {
            if (pending is not int index || stack.CurrentScreen is Drawable { IsLoaded: false })
                return;

            pending = null;
            show(index);
        }

        private void show(int index)
        {
            if (index == current)
                return;

            // Exit first: exiting the only screen raises ScreenExited, which clears current.
            stack.CurrentScreen?.Exit();
            current = index;
            stack.Push(destinations[index]());
        }

        private sealed partial class InputBlocker : Drawable
        {
            public InputBlocker()
            {
                RelativeSizeAxes = Axes.Both;
                AlwaysPresent = true;
            }

            public bool Active { get; set; }

            public override bool HandlePositionalInput => Active;

            protected override bool OnMouseDown(MouseDownEvent e) => true;

            protected override bool OnClick(ClickEvent e) => true;

            protected override bool OnHover(HoverEvent e) => true;
        }
    }
}
