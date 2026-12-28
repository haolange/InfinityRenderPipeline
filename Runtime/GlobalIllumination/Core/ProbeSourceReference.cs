using System;

namespace InfinityTech.Rendering.GlobalIllumination
{
    /// <summary>
    /// What a gather source reads: a surfel, a cluster of surfels, the sky, or nothing (absorbed: the unused end of a probe's
    /// list).
    ///
    /// bits 0-19   a cooked surfel's index in its page, or a cluster's index among its page's clusters (bit 29); for a runtime
    ///             surfel (bit 30) its slot after the page's cooked surfels (bits 0-11) and the generation of the slot it was
    ///             resolved against (bits 12-17): a slot advances its generation when it is recycled, and a reference with
    ///             another generation reads as absorbed.
    /// bits 20-24  the page: 0 the probe's own page, d > 0 the probe page's dependency d - 1.
    /// bit 29      a cluster (SurfelClusterRecord).
    /// bit 30      a runtime surfel.
    /// bit 31      no surface: the sky (bit 0 set) or absorbed (bit 0 clear).
    /// </summary>
    public static class ProbeSourceReference
    {
        public const uint Absorb = 0x80000000u;
        public const uint Sky = 0x80000001u;
        public const int MaxSurfelsPerPage = 1 << 20;
        public const int MaxRuntimeSlots = 1 << 12;
        public const int MaxDependencies = PayloadFormat.MaxDependencies;
        public const int GenerationCount = 64;

        private const uint NoSurfaceBit = 0x80000000u;
        private const uint RuntimeBit = 0x40000000u;
        private const uint ClusterBit = 0x20000000u;
        private const int GenerationShift = 12;
        private const int DependencyShift = 20;

        public static uint Surfel(int surfelIndex, int dependency) => PackIndex(surfelIndex) | PackDependency(dependency);

        public static uint Cluster(int clusterIndex, int dependency) => ClusterBit | PackIndex(clusterIndex) | PackDependency(dependency);

        public static uint RuntimeSurfel(int slot, int generation, int dependency)
        {
            if ((uint)slot >= MaxRuntimeSlots)
            {
                throw new ArgumentOutOfRangeException(nameof(slot));
            }
            if ((uint)generation >= GenerationCount)
            {
                throw new ArgumentOutOfRangeException(nameof(generation));
            }
            return RuntimeBit | (uint)slot | (uint)generation << GenerationShift | PackDependency(dependency);
        }

        // A surfel, cooked or runtime, or a cluster.
        public static bool IsSurface(uint source) => (source & NoSurfaceBit) == 0u;

        public static bool IsCluster(uint source) => (source & (NoSurfaceBit | ClusterBit)) == ClusterBit;

        public static bool IsRuntimeSurfel(uint source) => (source & (NoSurfaceBit | RuntimeBit)) == RuntimeBit;

        // A cooked surfel's index in its page, or a cluster's among its page's clusters.
        public static int Index(uint source) => (int)(source & (MaxSurfelsPerPage - 1));

        public static int RuntimeSlot(uint source) => (int)(source & (MaxRuntimeSlots - 1));

        public static int Generation(uint source) => (int)((source >> GenerationShift) & (GenerationCount - 1));

        public static int Dependency(uint source) => (int)((source >> DependencyShift) & MaxDependencies);

        // The same surface read through another dependency.
        public static uint WithDependency(uint source, int dependency) => (source & ~((uint)MaxDependencies << DependencyShift)) | PackDependency(dependency);

        private static uint PackIndex(int index)
        {
            if ((uint)index >= MaxSurfelsPerPage)
            {
                throw new ArgumentOutOfRangeException(nameof(index));
            }
            return (uint)index;
        }

        private static uint PackDependency(int dependency)
        {
            if ((uint)dependency > MaxDependencies)
            {
                throw new ArgumentOutOfRangeException(nameof(dependency));
            }
            return (uint)dependency << DependencyShift;
        }
    }
}
