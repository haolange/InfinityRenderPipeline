using InfinityTech.Core;
using InfinityTech.Rendering.AnalyticShadow;

namespace InfinityTech.Rendering.SceneModules
{
    /// <summary>
    /// Persistent analytic occluder table on <see cref="SceneWorld"/>. Per-camera spatial acceleration contexts are
    /// owned per camera state.
    /// </summary>
    internal sealed class AnalyticShadowModule
    {
        public readonly SceneTable<InfinityAnalyticOccluder> table = new SceneTable<InfinityAnalyticOccluder>();

        public void Prepare() => table.Prepare(InfinityAnalyticOccluder.s_Registry);

        public void Commit() => table.Commit();

        public void Rollback() => table.Rollback();
    }
}
