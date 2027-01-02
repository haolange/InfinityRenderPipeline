using UnityEngine;
using InfinityTech.Rendering.RenderGraph;
using UnityEngine.Rendering;
using UnityEngine.Profiling;
using InfinityTech.Rendering.MeshPipeline;

namespace InfinityTech.Rendering.Pipeline
{
    // Pass IDs are public. Keep existing values stable and enumerate declared IDs, not the gaps.
    public enum CustomSamplerId
    {
        ComputeColorGradingLUT,
        RasterDepth,
        RasterDepthRecovery,
        RasterDBuffer,
        RasterDirectDecals,
        RasterDirectDecalReplaceA,
        RasterDirectDecalReplaceB,
        RasterGBuffer,
        RasterObjectMotion,
        RasterCameraMotion,
        ComputeHiZ,
        ComputeEarlyFurthestHiZ,
        ComputeHalfResDownsample,
        RasterCascadeShadow,
        RasterLocalShadow,
        RasterShadowDepthTileCopy,
        ComputeShadowMoments,
        ComputeAtmosphericLUT,
        ComputeShadingLookup,
        ComputeLightTileMask,
        ComputeLightCookies,
        ComputeReflectionProbes,
        RasterReflections,
        ComputeGroundTruthOcclusion,
        RayTracingOcclusion = 25,
        UploadRayTracingInstances,
        ComputeRayTracingGeometryCopy,
        RayTracingSceneBuild,
        UploadGlobalIllumination,
        ComputeGlobalIlluminationScatter,
        RayTracingGlobalIlluminationVisibility,
        RasterGlobalIlluminationShadow,
        RasterGlobalIlluminationMaterialCapture,
        ComputeGlobalIlluminationShadowResolve,
        ComputeGlobalIlluminationSurfelRelighting,
        ComputeGlobalIlluminationClusterAverage,
        ComputeGlobalIlluminationProbeGather,
        ComputeGlobalIlluminationSeamResolve,
        ComputeGlobalIlluminationReflectionRelighting,
        ComputeGlobalIlluminationSurfelSweep,
        RayTracingGlobalIlluminationTransport,
        ComputeAmbientOcclusionDenoise,
        ComputeContactShadow,
        ComputeScreenSpaceReflection,
        ComputeScreenSpaceIndirect,
        ComputeTemporalColorPyramid,
        RasterDeferredShading,
        RasterEmissive,
        RasterForward,
        RasterSubsurfaceExtract = 51,
        RasterSubsurfaceScatter,
        ComputeAtmosphericSkyAndFog,
        ComputeVolumetricFog,
        ComputeVolumetricCloud,
        ComputeFogComposite,
        RasterTranslucentDepth,
        RasterTranslucentT0,
        RasterTranslucentT1,
        RasterTranslucentT2,
        ComputeColorPyramid,
        ComputeBloom = 64,
        RasterPostCombine,
        ComputeExposure,
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
        ComputeDebugView,
#endif
        RasterSceneWireDepth,
        RasterSceneWireComposite,
        RasterGizmos,
        RasterUIOverlay,
        RasterOutputCopy,
        RasterEditorOverlayDepth,
        RasterFinalOutput,
        ComputeTemporalFSRAccumulate,
        ComputeTemporalFSRClear,
        ComputeTemporalFSRFinalizeLuma,
        ComputeTemporalFSRLumaInstability,
        ComputeTemporalFSRLumaPyramid,
        ComputeTemporalFSRPrepareInputs,
        ComputeTemporalFSRPrepareReactivity,
        ComputeTemporalFSRRCAS,
        ComputeTemporalFSRShadingChange,
        ComputeTemporalFSRShadingPyramid,
        ComputeTemporalNativeAA,
        ComputeTemporalNativeUpscale,
        ComputeTemporalSGSRActivate,
        ComputeTemporalSGSRConvert,
        ComputeTemporalSGSRSharpen,
        ComputeTemporalSGSRUpscale,
        ComputeTemporalSTPPreTAA,
        ComputeTemporalSTPSetup,
        ComputeTemporalSTPSharpen,
        ComputeTemporalSTPTAA,
        RasterDecalTextureCopy,
        UploadAnalyticShadowData,
        UploadLightData,
        UploadReflectionData,
        UploadDecalData,
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
        ComputeCaptureDepth,
        ComputeCaptureLightMask,
        ComputeCaptureRadiance,
        CopyCaptureNormalFrame,
#endif
        UploadCameraPreamble,
        UploadFramePreamble,
        RasterTranslucentHalfDepth,
        RasterTranslucentHalfT0,
        RasterTranslucentHalfT2,
        RasterTranslucentResolveT0,
        RasterTranslucentResolveT2,
        Max,
    }

    internal enum EFeatureProfileId
    {
        GlobalIllumination,
        SceneAcceleration,
        AmbientOcclusion,
        DirectDecals,
        DecalAtlas,
        SubsurfaceScattering,
        TemporalReconstruction,
        PostProcessing,
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
        FrameCapture,
#endif
    }

    // Semantic graph resources are RGResourceKey (registered in RGScoper); plain shader property IDs stay int.
    public static class InfinityShaderIDs
    {
        public static readonly RGResourceKey PreDebugColorBuffer = new RGResourceKey("_PreDebugColorTexture");
        public static readonly RGResourceKey DebugViewBuffer = new RGResourceKey("_DebugViewTexture");
        public static readonly RGResourceKey DisplayDepthBuffer = new RGResourceKey("_DisplayDepthTexture");
        public static readonly RGResourceKey DepthBuffer = new RGResourceKey("_DepthTexture");
        public static readonly RGResourceKey HistoryDepthBuffer = new RGResourceKey("_HistoryDepthTexture");
        public static readonly RGResourceKey HiZClosestBuffer = new RGResourceKey("_HiZClosestTexture");
        public static readonly RGResourceKey HiZFurthestBuffer = new RGResourceKey("_HiZFurthestTexture");
        public static readonly RGResourceKey HalfResDepthBuffer = new RGResourceKey("_HalfResDepthTexture");
        public static readonly RGResourceKey HalfResNormalBuffer = new RGResourceKey("_HalfResNormalTexture");
        public static readonly RGResourceKey DBufferA = new RGResourceKey("_DBufferTextureA");
        public static readonly RGResourceKey DBufferB = new RGResourceKey("_DBufferTextureB");
        public static readonly RGResourceKey DBufferC = new RGResourceKey("_DBufferTextureC");
        public static readonly RGResourceKey GBufferA = new RGResourceKey("_GBufferTextureA");
        public static readonly RGResourceKey GBufferB = new RGResourceKey("_GBufferTextureB");
        public static readonly RGResourceKey HistoryGBufferB = new RGResourceKey("_HistoryGBufferTextureB");
        public static readonly RGResourceKey SidebandBuffer = new RGResourceKey("_SidebandTexture");
        public static readonly RGResourceKey MotionBuffer = new RGResourceKey("_MotionTexture");
        public static readonly RGResourceKey CascadeShadowMap = new RGResourceKey("_CascadeShadowMapTexture");
        public static readonly RGResourceKey LocalShadowMap = new RGResourceKey("_LocalShadowMapTexture");
        public static readonly RGResourceKey ReflectionProbeAtlas = new RGResourceKey("_ReflectionProbeAtlasTexture");
        public static readonly RGResourceKey RasterReflectionBuffer = new RGResourceKey("_RasterReflectionTexture");
        public static readonly RGResourceKey LightCookieAtlas = new RGResourceKey("_LightCookieAtlasTexture");
        public static readonly RGResourceKey CachedLocalShadowMap = new RGResourceKey("_CachedLocalShadowMapTexture");
        public static readonly RGResourceKey CascadeShadowMoments = new RGResourceKey("_CascadeShadowMomentsTexture");
        public static readonly RGResourceKey LocalShadowMoments = new RGResourceKey("_LocalShadowMomentsTexture");
        public static readonly RGResourceKey AtmosphereTransmittanceLUT = new RGResourceKey("_AtmosphereTransmittanceLUT");
        public static readonly RGResourceKey AtmosphereScatteringLUT = new RGResourceKey("_AtmosphereScatteringLUT");
        public static readonly RGResourceKey AtmosphereMultiScatteringLUT = new RGResourceKey("_AtmosphereMultiScatteringLUT");
        public static readonly RGResourceKey AtmosphereSkyViewLUT = new RGResourceKey("_AtmosphereSkyViewLUT");
        public static readonly RGResourceKey AtmosphereAerialPerspectiveLUT = new RGResourceKey("_AtmosphereAerialPerspectiveLUT");
        public static readonly RGResourceKey AtmosphereCubemap = new RGResourceKey("_AtmosphereCubemap");
        public static readonly RGResourceKey AtmosphereSunBuffer = new RGResourceKey("_AtmosphereSunBuffer");
        public static readonly RGResourceKey AtmosphereSkySH = new RGResourceKey("_AtmosphereSkySH");
        public static readonly RGResourceKey AtmosphereGGXPrefilter = new RGResourceKey("_AtmosphereGGXPrefilter");
        public static readonly RGResourceKey PreviewEnvironmentCubemap = new RGResourceKey("_PreviewEnvironmentCubemap");
        public static readonly RGResourceKey PreviewSkySH = new RGResourceKey("_PreviewSkySH");
        public static readonly RGResourceKey PreviewGGXPrefilter = new RGResourceKey("_PreviewGGXPrefilter");
        public static readonly RGResourceKey CustomSkyCubemap = new RGResourceKey("_CustomSkyCubemap");
        public static readonly RGResourceKey CustomSkySH = new RGResourceKey("_CustomSkySH");
        public static readonly RGResourceKey CustomSkyGGXPrefilter = new RGResourceKey("_CustomSkyGGXPrefilter");
        public static readonly RGResourceKey ShadingLookup = new RGResourceKey("_ShadingLookupTexture");
        public static readonly RGResourceKey PreIntegratedSkin = new RGResourceKey("_PreIntegratedSkinTexture");
        public static readonly RGResourceKey DiffusionProfiles = new RGResourceKey("_DiffusionProfileBuffer");
        public static readonly RGResourceKey OcclusionBuffer = new RGResourceKey("_OcclusionTexture");
        public static readonly RGResourceKey OcclusionHalfBuffer = new RGResourceKey("_OcclusionHalfTexture");
        public static readonly RGResourceKey SpatialTempBuffer = new RGResourceKey("_SpatialTempTexture");
        public static readonly RGResourceKey HistoryRTAOHitDistanceBuffer = new RGResourceKey("_HistoryRTAOHitDistance");
        public static readonly RGResourceKey HistoryOcclusionBuffer = new RGResourceKey("_HistoryOcclusionTexture");
        public static readonly RGResourceKey RTAOHitDistanceBuffer = new RGResourceKey("_RTAOHitDistanceTexture");
        public static readonly RGResourceKey ContactShadowBuffer = new RGResourceKey("_ContactShadowTexture");
        public static readonly RGResourceKey ContactShadowMaskBuffer = new RGResourceKey("_ContactShadowMaskTexture");
        public static readonly RGResourceKey LightTileMaskBuffer = new RGResourceKey("_LightTileMaskBuffer");
        public static readonly RGResourceKey SSRBuffer = new RGResourceKey("_SSRTexture");
        public static readonly RGResourceKey SSRConfidenceBuffer = new RGResourceKey("_SSRConfidenceTexture");
        public static readonly RGResourceKey SSRResolvedConfidenceBuffer = new RGResourceKey("_SSRResolvedConfidence");
        public static readonly RGResourceKey SSRTemporalConfidenceBuffer = new RGResourceKey("_SSRTemporalConfidence");
        public static readonly RGResourceKey SSRFilteredConfidenceBuffer = new RGResourceKey("_SSRFilteredConfidence");
        public static readonly RGResourceKey HistorySSRConfidenceBuffer = new RGResourceKey("_HistorySSRConfidence");
        public static readonly RGResourceKey SSRRayHitBuffer = new RGResourceKey("_SSRRayHitTexture");
        public static readonly RGResourceKey SSRResolvedBuffer = new RGResourceKey("_SSRResolvedTexture");
        public static readonly RGResourceKey SSRHitDistanceBuffer = new RGResourceKey("_SSRHitDistanceTexture");
        public static readonly RGResourceKey SSRFilteredBuffer = new RGResourceKey("_SSRFilteredTexture");
        public static readonly RGResourceKey SSRTemporalBuffer = new RGResourceKey("_SSRTemporalTexture");
        public static readonly RGResourceKey SSRDebugBuffer = new RGResourceKey("_SSRDebugTexture");
        public static readonly RGResourceKey SSRVarianceBuffer = new RGResourceKey("_SSRVarianceTexture");
        public static readonly RGResourceKey HistorySSRRadianceBuffer = new RGResourceKey("_HistorySSRRadianceTexture");
        public static readonly RGResourceKey HistorySSRVarianceBuffer = new RGResourceKey("_HistorySSRVarianceTexture");
        public static readonly RGResourceKey SSGIBuffer = new RGResourceKey("_SSGITexture");
        public static readonly RGResourceKey SSGIConfidenceBuffer = new RGResourceKey("_SSGIConfidenceTexture");
        public static readonly RGResourceKey SSGIRayHitBuffer = new RGResourceKey("_SSGIRayHitTexture");
        public static readonly RGResourceKey SSGITraceRadianceBuffer = new RGResourceKey("_SSGITraceRadianceTexture");
        public static readonly RGResourceKey SSGITraceConfidenceBuffer = new RGResourceKey("_SSGITraceConfidence");
        public static readonly RGResourceKey SSGITemporalConfidenceBuffer = new RGResourceKey("_SSGITemporalConfidence");
        public static readonly RGResourceKey SSGIFilteredConfidenceBuffer = new RGResourceKey("_SSGIFilteredConfidence");
        public static readonly RGResourceKey HistorySSGIConfidenceBuffer = new RGResourceKey("_HistorySSGIConfidence");
        public static readonly RGResourceKey TemporalColorMipConfidenceBuffer = new RGResourceKey("_TemporalColorMipConfidence");
        public static readonly RGResourceKey SSGIHitDistanceBuffer = new RGResourceKey("_SSGIHitDistanceTexture");
        public static readonly RGResourceKey SSGIFilteredBuffer = new RGResourceKey("_SSGIFilteredTexture");
        public static readonly RGResourceKey SSGITemporalBuffer = new RGResourceKey("_SSGITemporalTexture");
        public static readonly RGResourceKey SSGIVarianceBuffer = new RGResourceKey("_SSGIVarianceTexture");
        public static readonly RGResourceKey HistorySSGIRadianceBuffer = new RGResourceKey("_HistorySSGIRadianceTexture");
        public static readonly RGResourceKey HistorySSGIVarianceBuffer = new RGResourceKey("_HistorySSGIVarianceTexture");
        public static readonly RGResourceKey HistorySSGINarrowBuffer = new RGResourceKey("_HistorySSGINarrowTexture");
        public static readonly RGResourceKey HistorySSGINarrowConfidenceBuffer = new RGResourceKey("_HistorySSGINarrowConfidence");
        public static readonly RGResourceKey LightingBuffer = new RGResourceKey("_LightingTexture");
        public static readonly RGResourceKey TemporalColorMipBuffer = new RGResourceKey("_TemporalColorMipTexture");
        public static readonly RGResourceKey TemporalColorSourceBuffer = new RGResourceKey("_TemporalColorSourceTexture");
        public static readonly RGResourceKey FoggedSceneColorBuffer = new RGResourceKey("_FoggedSceneColorTexture");
        public static readonly RGResourceKey ReactiveMaskBuffer = new RGResourceKey("_ReactiveMaskTexture");
        public static readonly RGResourceKey HistoryVolumetricFogBuffer = new RGResourceKey("_HistoryVolumetricFogTexture");
        public static readonly RGResourceKey HistoryVolumetricFogTransmittanceBuffer = new RGResourceKey("_HistoryVolumetricFogTransmittance");
        public static readonly RGResourceKey HistoryVolumetricCloudBuffer = new RGResourceKey("_HistoryVolumetricCloudTexture");
        public static readonly RGResourceKey HistoryVolumetricCloudTransmittanceBuffer = new RGResourceKey("_HistoryVolumetricCloudTransmittance");
        public static readonly RGResourceKey AtmosphereAerialTransmittance = new RGResourceKey("_AtmosphereAerialTransmittance");
        public static readonly RGResourceKey SubsurfaceIrradianceBuffer = new RGResourceKey("_SubsurfaceIrradianceTexture");
        public static readonly RGResourceKey VolumetricFogBuffer = new RGResourceKey("_VolumetricFogTexture");
        public static readonly RGResourceKey VolumetricFogTransmittanceBuffer = new RGResourceKey("_VolumetricFogTransmittance");
        public static readonly RGResourceKey VolumetricCloudBuffer = new RGResourceKey("_VolumetricCloudTexture");
        public static readonly RGResourceKey VolumetricCloudTransmittanceBuffer = new RGResourceKey("_VolumetricCloudTransmittance");
        public static readonly RGResourceKey TranslucentDepthBuffer = new RGResourceKey("_TranslucentDepthTexture");
        public static readonly RGResourceKey ColorPyramidBuffer = new RGResourceKey("_ColorPyramidTexture");
        public static readonly RGResourceKey TemporalOutputBuffer = new RGResourceKey("_TemporalOutputTexture");
        public static readonly RGResourceKey TemporalAccumulationBuffer = new RGResourceKey("_TemporalAccumulationBuffer");
        public static readonly RGResourceKey TAAReprojectionBuffer = new RGResourceKey("_TAAReprojectionBuffer");
        public static readonly RGResourceKey TAAConfidenceBuffer = new RGResourceKey("_TAAConfidenceTexture");
        public static readonly RGResourceKey PostProcessBuffer = new RGResourceKey("_PostProcessTexture");
        public static readonly RGResourceKey DisplayColorBuffer = new RGResourceKey("_DisplayColorTexture");
        public static readonly RGResourceKey BloomBuffer = new RGResourceKey("_BloomTexture");
        public static readonly RGResourceKey CombineLookupTexture = new RGResourceKey("CombineLookupTexture");
        public static readonly RGResourceKey ExposureEVBuffer = new RGResourceKey("_ExposureEVTexture");
        public static readonly int MainTexture = Shader.PropertyToID("_MainTex");
        public static readonly int ScaleBias = Shader.PropertyToID("_ScaleBais");
    }

    public static class InfinityPassIDs
    {
        public static readonly ShaderTagId RasterDepthPass = new ShaderTagId("RasterDepthPass");
        public static readonly ShaderTagId RasterDBufferPass = new ShaderTagId("RasterDBufferPass");
        public static readonly ShaderTagId RasterDirectDecalPass = new ShaderTagId("RasterDirectDecalPass");
        public static readonly ShaderTagId RasterDirectDecalReplaceAPass = new ShaderTagId("RasterDirectDecalReplaceAPass");
        public static readonly ShaderTagId RasterDirectDecalReplaceBPass = new ShaderTagId("RasterDirectDecalReplaceBPass");
        public static readonly ShaderTagId RasterGBufferPass = new ShaderTagId("RasterGBufferPass");
        public static readonly ShaderTagId RasterShadowPass = new ShaderTagId("RasterShadowPass");
        public static readonly ShaderTagId RasterSurfelCapturePass = new ShaderTagId("RasterSurfelCapturePass");
        public static readonly ShaderTagId RasterEmissivePass = new ShaderTagId("RasterEmissivePass");
        public static readonly ShaderTagId RasterForwardPass = new ShaderTagId("RasterForwardPass");
        public static readonly ShaderTagId RasterReflectionPass = new ShaderTagId("RasterReflectionPass");
        public static readonly ShaderTagId RasterTranslucentDepthPass = new ShaderTagId("RasterTranslucentDepthPass");
        public static readonly ShaderTagId RasterTranslucentT0Pass = new ShaderTagId("RasterTranslucentT0Pass");
        public static readonly ShaderTagId RasterTranslucentT1Pass = new ShaderTagId("RasterTranslucentT1Pass");
        public static readonly ShaderTagId RasterTranslucentT2Pass = new ShaderTagId("RasterTranslucentT2Pass");
    }

    // The desktop pipeline's mesh pass table (R1: data of the pipeline). InfinityRenderPipeline hands it to the base through
    // its capabilities; each id indexes all, and the pipeline hands every mesh pass class the ids it draws.
    internal static class InfinityMeshPasses
    {
        internal const int OpaqueQueueMax = 2999;
        internal const int TranslucentQueueMin = 3000;
        internal const int TranslucentQueueMax = 5000;
        internal const int HalfQueue = MaterialPipeline.MaterialRouteUtility.HalfResolutionQueue;

        internal static readonly MeshPassDesc[] all =
        {
            new MeshPassDesc("RasterDepthPass", "Depth", 0, OpaqueQueueMax),
            new MeshPassDesc("RasterGBufferPass", "GBuffer", 0, OpaqueQueueMax),
            new MeshPassDesc("RasterForwardPass", "Forward", 0, OpaqueQueueMax),
            new MeshPassDesc("MotionVectors", "Motion", 0, OpaqueQueueMax, EMeshEntityFlags.ObjectMotion, requirePreviousTransforms: true),
            new MeshPassDesc("RasterShadowPass", "Shadow", 0, OpaqueQueueMax, EMeshEntityFlags.CastShadow),
            new MeshPassDesc("RasterTranslucentDepthPass", "TranslucentDepth", TranslucentQueueMin, TranslucentQueueMax),
            new MeshPassDesc("RasterTranslucentT0Pass", "TranslucentT0", TranslucentQueueMin, HalfQueue - 1,
                requirePreviousTransforms: true, sortKey: EMeshSortKey.TranslucentColor),
            new MeshPassDesc("RasterTranslucentT1Pass", "TranslucentT1", TranslucentQueueMin, TranslucentQueueMax,
                requirePreviousTransforms: true, sortKey: EMeshSortKey.TranslucentColor),
            new MeshPassDesc("RasterTranslucentT2Pass", "TranslucentT2", TranslucentQueueMin, HalfQueue - 1,
                requirePreviousTransforms: true, sortKey: EMeshSortKey.TranslucentColor),
            new MeshPassDesc("RasterEmissivePass", "Emissive", 0, OpaqueQueueMax),
            // Global illumination's occluders of light visibility (the ShadowMap producer): the shadow pass of the entities
            // that affect indirect lighting and cast shadows, the same set the ray tracing scene masks as occluders.
            new MeshPassDesc("RasterShadowPass", "GlobalIlluminationOccluder", 0, OpaqueQueueMax, EMeshEntityFlags.CastShadow | EMeshEntityFlags.AffectIndirect),
            new MeshPassDesc("RasterTranslucentT0Pass", "TranslucentHalfT0", HalfQueue, HalfQueue,
                requirePreviousTransforms: true, sortKey: EMeshSortKey.TranslucentColor),
            new MeshPassDesc("RasterTranslucentT2Pass", "TranslucentHalfT2", HalfQueue, HalfQueue,
                requirePreviousTransforms: true, sortKey: EMeshSortKey.TranslucentColor),
        };

        internal static readonly MeshPassId TranslucentHalfT0 = new MeshPassId(11);
        internal static readonly MeshPassId TranslucentHalfT2 = new MeshPassId(12);
        internal static readonly MeshPassId Depth = new MeshPassId(0);
        internal static readonly MeshPassId GBuffer = new MeshPassId(1);
        internal static readonly MeshPassId Emissive = new MeshPassId(9);
        internal static readonly MeshPassId Forward = new MeshPassId(2);
        internal static readonly MeshPassId Motion = new MeshPassId(3);
        internal static readonly MeshPassId Shadow = new MeshPassId(4);
        internal static readonly MeshPassId TranslucentDepth = new MeshPassId(5);
        internal static readonly MeshPassId TranslucentT0 = new MeshPassId(6);
        internal static readonly MeshPassId TranslucentT1 = new MeshPassId(7);
        internal static readonly MeshPassId TranslucentT2 = new MeshPassId(8);
        internal static readonly MeshPassId GlobalIlluminationOccluder = new MeshPassId(10);
    }

    public static class InfinityRenderQueue
    {
        public enum Priority
        {
            Background = UnityEngine.Rendering.RenderQueue.Background,
            OpaqueLast = UnityEngine.Rendering.RenderQueue.GeometryLast,
            TransparentFirst = UnityEngine.Rendering.RenderQueue.Transparent,
            TransparentLast = UnityEngine.Rendering.RenderQueue.Transparent + 500,
        }
        public static readonly RenderQueueRange k_RenderQueue_AllOpaque = new RenderQueueRange { lowerBound = (int)Priority.Background, upperBound = (int)Priority.OpaqueLast };
        public static readonly RenderQueueRange k_RenderQueue_AllTransparent = new RenderQueueRange { lowerBound = (int)Priority.TransparentFirst, upperBound = (int)Priority.TransparentLast };
    }
}
