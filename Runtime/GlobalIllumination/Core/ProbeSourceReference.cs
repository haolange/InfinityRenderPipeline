namespace InfinityTech.Rendering.GlobalIllumination
{
    /// <summary>
    /// What a probe sees along one gather direction: a surfel (bits 0-19 its index in its page, bits 20-27 the page: 0 the
    /// probe's own page, d > 0 the probe page's dependency d - 1), the sky, or nothing that relights (absorbed: the ray hit a
    /// back face or found no surfel).
    /// </summary>
    public static class ProbeSourceReference
    {
        public const uint Sky = 0xFFFFFFFFu;
        public const uint Absorb = 0xFFFFFFFEu;
        public const int MaxSurfelsPerPage = 1 << 20;
        public const int MaxDependencies = 255;

        public static uint Surfel(int surfelIndex, int dependency)
        {
            if ((uint)surfelIndex >= MaxSurfelsPerPage || (uint)dependency > MaxDependencies)
            {
                throw new System.ArgumentOutOfRangeException(nameof(surfelIndex));
            }
            return (uint)surfelIndex | ((uint)dependency << 20);
        }

        public static bool IsSurfel(uint source) => source < Absorb;

        public static int SurfelIndex(uint source) => (int)(source & 0xFFFFFu);

        public static int Dependency(uint source) => (int)((source >> 20) & 0xFFu);
    }
}
