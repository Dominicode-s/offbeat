using System;
using osu.Framework.Allocation;
using osu.Framework.Graphics.Containers;

namespace Offbeat.Game.Tests.Visual
{
    /// <summary>Caches the given objects for its children, as the game would.</summary>
    public partial class TestDependencies : Container
    {
        private readonly (Type Type, object Value)[] cached;

        public TestDependencies(params (Type Type, object Value)[] cached)
        {
            this.cached = cached;
        }

        protected override IReadOnlyDependencyContainer CreateChildDependencies(IReadOnlyDependencyContainer parent)
        {
            var dependencies = new DependencyContainer(base.CreateChildDependencies(parent));
            foreach (var (type, value) in cached)
                dependencies.CacheAs(type, value);
            return dependencies;
        }
    }
}
