using System;
using System.Collections.Generic;
using Offbeat.Game.Graphics;
using Offbeat.Game.Screens;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Graphics.Shapes;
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

        public OffbeatScreen? CurrentScreen => stack.CurrentScreen as OffbeatScreen;

        /// <summary>Adds a rail destination. <paramref name="create"/> makes a fresh screen each time it's opened.</summary>
        public void AddDestination(string title, Func<OffbeatScreen> create)
        {
            destinations.Add(create);
            Rail.Add(title);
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
    }
}
