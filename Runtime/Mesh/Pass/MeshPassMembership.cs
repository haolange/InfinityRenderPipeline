using Unity.Burst;
using Unity.Collections;

namespace InfinityTech.Rendering.MeshPipeline
{
    /// <summary>Pass membership of one entity record against a pass's required flags and set table.</summary>
    internal static class MeshPassMembership
    {
        public static int PassSet(in MeshEntity entity, EMeshEntityFlags requireFlags)
        {
            if (entity.elementSetIndex < 0 || (entity.desc.flags & requireFlags) != requireFlags)
            {
                return -1;
            }
            return entity.elementSetIndex;
        }

        [BurstCompile]
        public static bool IsMember(in MeshEntity entity, EMeshEntityFlags requireFlags, in NativeArray<PassElementSetInfo> setInfo)
        {
            int set = PassSet(entity, requireFlags);
            return set >= 0 && (uint)set < (uint)setInfo.Length && setInfo[set].hasAny != 0;
        }
    }
}
