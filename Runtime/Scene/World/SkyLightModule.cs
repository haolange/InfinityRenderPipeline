using InfinityTech.Core;
using InfinityTech.Component;

namespace InfinityTech.Rendering.SceneModules
{
    /// <summary>
    /// The sky light module of the scene world: persistent table derived from <see cref="SkyLight.s_Registry"/> and
    /// deterministic winner resolution independent of registration order.
    /// </summary>
    internal sealed class SkyLightModule
    {
        public readonly SceneTable<SkyLight> table = new SceneTable<SkyLight>();

        public void Prepare() => table.Prepare(SkyLight.s_Registry);

        public void Commit() => table.Commit();

        public void Rollback() => table.Rollback();

        // Higher priority wins; equal priorities resolve deterministically by smallest entity id (R18).
        public bool ResolveActive(out SkyLight winner)
        {
            winner = null;
            int bestPriority = int.MinValue;
            ulong bestId = ulong.MaxValue;

            foreach (SkyLight candidate in table.components)
            {
                if (candidate == null || !candidate.isActiveAndEnabled)
                {
                    continue;
                }

                ulong entityId = UnityEntityId.ToUInt64(candidate);
                if (winner == null
                    || candidate.priority > bestPriority
                    || (candidate.priority == bestPriority && entityId < bestId))
                {
                    winner = candidate;
                    bestPriority = candidate.priority;
                    bestId = entityId;
                }
            }

            return winner != null;
        }
    }
}
