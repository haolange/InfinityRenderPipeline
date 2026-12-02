namespace InfinityTech.Rendering.Pipeline
{
    // Low-level SSGI settings consumed by SSGIPass. The work grid is always half resolution.
    public struct SSGISettings
    {
        // Quality (preset-driven unless Custom)
        // Hi-Z walk budget; the walk runs at most 4x this many cell steps.
        public int hiZSteps;
        // Cosine rays traced per work pixel.
        public int samples;
        public float temporalWeight;
        // Width of the variance clip box in standard deviations.
        public float temporalClampScale;
        // Artistic (always from the Volume). Rays end at the near/far planes and the screen edge.
        public ESSGIDenoiseMode denoiseMode;
        public bool traceBehind;
        public bool traceToward;
        public float intensity;
    }

    public static partial class QualityPresets
    {
        // Medium matches the Volume defaults.
        public static readonly SSGISettings[] SSGI =
        {
            new SSGISettings { hiZSteps = 12, samples = 1, temporalWeight = 0.95f, temporalClampScale = 2.0f },  // Low
            new SSGISettings { hiZSteps = 16, samples = 1, temporalWeight = 0.93f, temporalClampScale = 2.25f }, // Medium
            new SSGISettings { hiZSteps = 24, samples = 2, temporalWeight = 0.93f, temporalClampScale = 2.5f },  // High
            new SSGISettings { hiZSteps = 32, samples = 2, temporalWeight = 0.92f, temporalClampScale = 2.5f },  // Ultra
        };
    }
}
