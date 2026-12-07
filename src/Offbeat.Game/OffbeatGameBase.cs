using Offbeat.Game.Graphics;
using Offbeat.Resources;
using osu.Framework.Allocation;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.IO.Stores;
using osuTK;

namespace Offbeat.Game
{
    /// <summary>Shared by the game and the visual test browser: resources, fonts and scaling.</summary>
    public partial class OffbeatGameBase : osu.Framework.Game
    {
        protected override Container<Drawable> Content { get; }

        protected OffbeatGameBase()
        {
            // Scale with window size and DPI. Layouts are designed at 1366×768.
            base.Content.Add(Content = new DrawSizePreservingFillContainer
            {
                TargetDrawSize = new Vector2(1366, 768)
            });
        }

        [BackgroundDependencyLoader]
        private void load()
        {
            Resources.AddStore(new DllResourceStore(typeof(OffbeatResources).Assembly));

            foreach (string family in new[] { OffbeatFont.SANS_FAMILY, OffbeatFont.MONO_FAMILY })
            {
                foreach (var weight in new[] { FontWeight.Regular, FontWeight.Medium, FontWeight.SemiBold })
                    AddFont(Resources, $@"Fonts/{family}/{family}-{weight}");
            }
        }
    }
}
