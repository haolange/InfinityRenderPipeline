using InfinityTech.Rendering.RenderGraph;

namespace InfinityTech.Rendering.Pipeline
{
    // The graph key of each scene-color stage, derived once per camera from its resolved features (R18). A writer
    // registers only its own fixed output; a reader asks for a stage, never for whichever texture was registered last.
    // Each condition is the one its producer records under.
    internal readonly struct SceneColorKeys
    {
        internal readonly RGResourceKey opaque;
        internal readonly RGResourceKey fogged;
        internal readonly RGResourceKey resolved;

        internal SceneColorKeys(FrameFeatureSet features, bool temporalActive)
        {
            opaque = InfinityShaderIDs.LightingBuffer;
            fogged = features.ShouldRecord(EFrameFeature.VolumetricFog) || features.ShouldRecord(EFrameFeature.VolumetricCloud)
                ? InfinityShaderIDs.FoggedSceneColorBuffer : opaque;
            resolved = temporalActive ? InfinityShaderIDs.TemporalOutputBuffer : fogged;
        }

        // Debug eligibility is known only after the optional producers have recorded.
        internal static RGResourceKey Display(bool useDiagnostics)
        {
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
            if (useDiagnostics)
                return InfinityShaderIDs.DebugViewBuffer;
#endif
            return InfinityShaderIDs.PostProcessBuffer;
        }
    }
}
