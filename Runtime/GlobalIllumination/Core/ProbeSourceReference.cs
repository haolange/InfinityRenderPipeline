namespace InfinityTech.Rendering.GlobalIllumination
{
    /// <summary>
    /// What a probe sees along one gather direction: a surfel, the sky, or nothing that relights (absorbed: the ray hit a
    /// back face, left the volume or found no surfel). A surfel reference holds bits 0-19 its index in its page, bits 20-24
    /// the page (0 the probe's own page, d > 0 the probe page's dependency d - 1), bits 25-30 the generation of the surfel
    /// slot it was resolved against, and bit 31 clear. A cooked surfel's generation is always 0; a runtime surfel's slot
    /// advances its generation when it is recycled, and a reference with another generation reads as absorbed.
    /// </summary>
    public static class ProbeSourceReference
    {
        public const uint Sky = 0xFFFFFFFFu;
        public const uint Absorb = 0xFFFFFFFEu;
        public const int MaxSurfelsPerPage = 1 << 20;
        public const int MaxDependencies = PayloadFormat.MaxDependencies;
        public const int GenerationCount = 64;

        public static uint Surfel(int surfelIndex, int dependency) => Surfel(surfelIndex, dependency, 0);

        public static uint Surfel(int surfelIndex, int dependency, int generation)
        {
            if ((uint)surfelIndex >= MaxSurfelsPerPage)
            {
                throw new System.ArgumentOutOfRangeException(nameof(surfelIndex));
            }
            if ((uint)dependency > MaxDependencies)
            {
                throw new System.ArgumentOutOfRangeException(nameof(dependency));
            }
            return (uint)surfelIndex | ((uint)dependency << 20) | (((uint)generation & (GenerationCount - 1)) << 25);
        }

        public static bool IsSurfel(uint source) => (source & 0x80000000u) == 0u;

        public static int SurfelIndex(uint source) => (int)(source & 0xFFFFFu);

        public static int Dependency(uint source) => (int)((source >> 20) & 0x1Fu);

        public static int Generation(uint source) => (int)((source >> 25) & 0x3Fu);
    }
}
