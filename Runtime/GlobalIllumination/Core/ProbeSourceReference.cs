using System;

namespace InfinityTech.Rendering.GlobalIllumination
{
    /// <summary>
    /// What a probe sees along one gather direction, the solid angle around it included (<see cref="GatherSamples"/>): a
    /// surfel, or nothing that relights (absorbed: the ray hit a back face, left the volume or found no surfel), each with the
    /// part of the direction that is open sky; or the sky alone.
    ///
    /// bits 0-19   a cooked surfel's index in its page; for a runtime surfel (bit 30) its slot after the page's cooked surfels
    ///             (bits 0-11) and the generation of the slot it was resolved against (bits 12-17): a slot advances its
    ///             generation when it is recycled, and a reference with another generation reads as absorbed.
    /// bits 20-24  the surfel's page: 0 the probe's own page, d > 0 the probe page's dependency d - 1.
    /// bits 25-28  sixteenths of the direction: how many are sky, the surfel fills the others; of an emissive surfel (bit 29)
    ///             how many it covers, less one.
    /// bit 29      an emissive surfel, which names only its own part of the direction (ProbeGather).
    /// bit 30      a runtime surfel.
    /// bit 31      no surfel: the sky alone (bit 0 set) or absorbed (bit 0 clear).
    /// </summary>
    public static class ProbeSourceReference
    {
        public const uint Absorb = 0x80000000u;
        public const uint Sky = 0x80000001u;
        public const int MaxSurfelsPerPage = 1 << 20;
        public const int MaxRuntimeSlots = 1 << 12;
        public const int MaxDependencies = PayloadFormat.MaxDependencies;
        public const int GenerationCount = 64;
        // A direction in parts: the unit of SkyParts and EmissiveParts.
        public const int PartCount = 16;

        private const uint NoSurfelBit = 0x80000000u;
        private const uint RuntimeBit = 0x40000000u;
        private const uint EmissiveBit = 0x20000000u;
        private const int GenerationShift = 12;
        private const int DependencyShift = 20;
        private const int PartShift = 25;
        private const uint PartMask = 0xFu << PartShift;

        public static uint Surfel(int surfelIndex, int dependency)
        {
            if ((uint)surfelIndex >= MaxSurfelsPerPage)
            {
                throw new ArgumentOutOfRangeException(nameof(surfelIndex));
            }
            return (uint)surfelIndex | PackDependency(dependency);
        }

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

        public static bool IsSurfel(uint source) => (source & NoSurfelBit) == 0u;

        public static bool IsRuntimeSurfel(uint source) => (source & (NoSurfelBit | RuntimeBit)) == RuntimeBit;

        public static bool IsEmissive(uint source) => (source & (NoSurfelBit | EmissiveBit)) == EmissiveBit;

        // A cooked surfel's index in its page.
        public static int SurfelIndex(uint source) => (int)(source & (MaxSurfelsPerPage - 1));

        public static int RuntimeSlot(uint source) => (int)(source & (MaxRuntimeSlots - 1));

        public static int Generation(uint source) => (int)((source >> GenerationShift) & (GenerationCount - 1));

        public static int Dependency(uint source) => (int)((source >> DependencyShift) & MaxDependencies);

        /// <summary>The parts of the direction that are open sky (0-16); the source's surfel, if any, fills the others.</summary>
        public static int SkyParts(uint source) => source == Sky ? PartCount : IsEmissive(source) ? 0 : (int)((source & PartMask) >> PartShift);

        /// <summary>The parts of the direction an emissive surfel covers (1-16), 0 for any other source.</summary>
        public static int EmissiveParts(uint source) => IsEmissive(source) ? (int)((source & PartMask) >> PartShift) + 1 : 0;

        // The same surfel read through another dependency.
        public static uint WithDependency(uint source, int dependency) => (source & ~((uint)MaxDependencies << DependencyShift)) | PackDependency(dependency);

        // A surfel or nothing, beside skyParts of open sky.
        public static uint WithSky(uint source, int skyParts)
        {
            if ((uint)skyParts >= PartCount)
            {
                throw new ArgumentOutOfRangeException(nameof(skyParts));
            }
            return source | (uint)skyParts << PartShift;
        }

        public static uint WithEmissive(uint surfelSource, int parts)
        {
            if (parts < 1 || parts > PartCount)
            {
                throw new ArgumentOutOfRangeException(nameof(parts));
            }
            return surfelSource | EmissiveBit | (uint)(parts - 1) << PartShift;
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
