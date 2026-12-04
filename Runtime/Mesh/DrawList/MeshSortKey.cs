using Unity.Mathematics;

namespace InfinityTech.Rendering.MeshPipeline
{
    /// <summary>Draw ordering policy of a pass. State batches by pipeline/material/mesh; TranslucentColor sorts back-to-front.</summary>
    internal enum EMeshSortKey : byte
    {
        State,
        TranslucentColor
    }

    /// <summary>Priority in the high 16 bits, then distance from far to near in the low 32.</summary>
    internal static class TranslucentColorSortKey
    {
        public static ulong Eval(int priority, float distance)
        {
            ulong packedPriority = SortKeyPacking.SaturateSigned(priority, 16);
            return (packedPriority << 48) | DistanceFarFirst(distance);
        }

        /// <summary>Nonnegative distance as 32 bits; farther is smaller. NaN and negatives sort as nearest.</summary>
        public static ulong DistanceFarFirst(float distance)
        {
            if (!(distance > 0f))
            {
                return 0xFFFFFFFFul;
            }
            return 0xFFFFFFFFul - math.asuint(distance);
        }
    }
}
