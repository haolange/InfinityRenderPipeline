using UnityEngine;

namespace InfinityTech.Rendering.Pipeline
{
    // Shader properties that more than one pass binds under the same name. Each pass shader declares its own resource;
    // the name is the shared contract, so its ID exists once here.
    internal static class PassShaderIDs
    {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
        internal static readonly int Capture_SSRTileClass = Shader.PropertyToID("Capture_SSRTileClass");
#endif
        internal static readonly int InfinityHasProbes = Shader.PropertyToID("_InfinityHasProbes");
        internal static readonly int InfinitySourceDepth = Shader.PropertyToID("_InfinitySourceDepth");
        internal static readonly int InfinitySpecularOcclusionMode = Shader.PropertyToID("_InfinitySpecularOcclusionMode");
        internal static readonly int SRV_AerialPerspectiveLUT = Shader.PropertyToID("SRV_AerialPerspectiveLUT");
        internal static readonly int SRV_AerialTransmittance = Shader.PropertyToID("SRV_AerialTransmittance");
        internal static readonly int SRV_Age = Shader.PropertyToID("SRV_Age");
        internal static readonly int SRV_BentNormalTexture = Shader.PropertyToID("SRV_BentNormalTexture");
        internal static readonly int SRV_DepthTexture = Shader.PropertyToID("SRV_DepthTexture");
        internal static readonly int SRV_GBufferB = Shader.PropertyToID("SRV_GBufferB");
        internal static readonly int SRV_GBufferTextureA = Shader.PropertyToID("SRV_GBufferTextureA");
        internal static readonly int SRV_GBufferTextureB = Shader.PropertyToID("SRV_GBufferTextureB");
        internal static readonly int SRV_HiZClosestTexture = Shader.PropertyToID("SRV_HiZClosestTexture");
        internal static readonly int SRV_HistoryAge = Shader.PropertyToID("SRV_HistoryAge");
        internal static readonly int SRV_HistoryColorTexture = Shader.PropertyToID("SRV_HistoryColorTexture");
        internal static readonly int SRV_HistoryDepthTexture = Shader.PropertyToID("SRV_HistoryDepthTexture");
        internal static readonly int SRV_HistoryGBufferTextureB = Shader.PropertyToID("SRV_HistoryGBufferTextureB");
        internal static readonly int SRV_HistoryRadiance = Shader.PropertyToID("SRV_HistoryRadiance");
        internal static readonly int SRV_HistoryVariance = Shader.PropertyToID("SRV_HistoryVariance");
        internal static readonly int SRV_LightingTexture = Shader.PropertyToID("SRV_LightingTexture");
        internal static readonly int SRV_MotionTexture = Shader.PropertyToID("SRV_MotionTexture");
        internal static readonly int SRV_NormalTexture = Shader.PropertyToID("SRV_NormalTexture");
        internal static readonly int SRV_OcclusionTexture = Shader.PropertyToID("SRV_OcclusionTexture");
        internal static readonly int SRV_SceneColorTexture = Shader.PropertyToID("SRV_SceneColorTexture");
        internal static readonly int SRV_SSGITexture = Shader.PropertyToID("SRV_SSGITexture");
        internal static readonly int SRV_SSGIConfidenceTexture = Shader.PropertyToID("SRV_SSGIConfidenceTexture");
        internal static readonly int SRV_SSRTexture = Shader.PropertyToID("SRV_SSRTexture");
        internal static readonly int SRV_SSRConfidence = Shader.PropertyToID("SRV_SSRConfidence");
        internal static readonly int SRV_Sideband = Shader.PropertyToID("SRV_Sideband");
        internal static readonly int SRV_SkyViewLUT = Shader.PropertyToID("SRV_SkyViewLUT");
        internal static readonly int SRV_StencilTexture = Shader.PropertyToID("SRV_StencilTexture");
        internal static readonly int SRV_Temporal = Shader.PropertyToID("SRV_Temporal");
        internal static readonly int SRV_TransmittanceLUT = Shader.PropertyToID("SRV_TransmittanceLUT");
        internal static readonly int SRV_Variance = Shader.PropertyToID("SRV_Variance");
        internal static readonly int ScreenParams = Shader.PropertyToID("_ScreenParams");
        internal static readonly int ShadowCasterViewProj = Shader.PropertyToID("_ShadowCasterViewProj");
        internal static readonly int ShadowCasterBias = Shader.PropertyToID("_ShadowCasterBias");
        internal static readonly int ShadowCasterLight = Shader.PropertyToID("_ShadowCasterLight");
        internal static readonly int UAV_Age = Shader.PropertyToID("UAV_Age");
        internal static readonly int UAV_BentNormalTexture = Shader.PropertyToID("UAV_BentNormalTexture");
        internal static readonly int UAV_HitDistance = Shader.PropertyToID("UAV_HitDistance");
        internal static readonly int UAV_LightingTexture = Shader.PropertyToID("UAV_LightingTexture");
        internal static readonly int UAV_OcclusionTexture = Shader.PropertyToID("UAV_OcclusionTexture");
        internal static readonly int UAV_Output = Shader.PropertyToID("UAV_Output");
        internal static readonly int UAV_RayHit = Shader.PropertyToID("UAV_RayHit");
        internal static readonly int UAV_Sideband = Shader.PropertyToID("UAV_Sideband");
        internal static readonly int UAV_Temporal = Shader.PropertyToID("UAV_Temporal");
        internal static readonly int UAV_TileArgs = Shader.PropertyToID("UAV_TileArgs");
        internal static readonly int UAV_Variance = Shader.PropertyToID("UAV_Variance");
        internal static readonly int VolFog_AerialDistance = Shader.PropertyToID("VolFog_AerialDistance");
        internal static readonly int VolFog_MaxDistance = Shader.PropertyToID("VolFog_MaxDistance");
    }
}
