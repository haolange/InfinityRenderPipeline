namespace InfinityTech.Rendering.Pipeline
{
    // Low-level RTAO settings consumed by RTAOPass and shared AO denoiser.
    public struct RTAOSettings
    {
        // Quality
        public int numRays;
        public bool halfResolution;
        // Artistic and denoising
        public float radius;
        public float intensity;
        public float sharpness;
        public float temporalScale;
        public float temporalWeight;
    }

    public static partial class QualityPresets
    {
        public static readonly RTAOSettings[] RTAO =
        {
            new RTAOSettings { numRays = 1, halfResolution = true },   // Low
            new RTAOSettings { numRays = 2, halfResolution = true },   // Medium
            new RTAOSettings { numRays = 2, halfResolution = false },  // High
            new RTAOSettings { numRays = 4, halfResolution = false },  // Ultra
        };
    }
}
