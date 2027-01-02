using System;
using InfinityTech.Core;
using UnityEngine;
using UnityEngine.Rendering;

namespace InfinityTech.Rendering.Pipeline
{
    // Every compute kernel the pipeline dispatches, resolved once from RuntimeShaders when resources load or a compute
    // shader is imported. A kernel a feature needs reports its missing reason through FeatureRegistry; any other
    // kernel fails resolution in RequireUngatedKernels.
    internal sealed class PipelineKernels
    {
        internal readonly ComputeKernel hiZClosest;
        internal readonly ComputeKernel hiZFurthest;
        internal readonly ComputeKernel halfResDownsample;

        internal readonly ComputeKernel lightTileMask;
        internal readonly ComputeKernel cookieCopy2D;
        internal readonly ComputeKernel cookieCubeToOctahedral;
        internal readonly ComputeKernel cookieDownsample;
        internal readonly ComputeKernel filterCubeToArray;
        internal readonly ComputeKernel filterArrayToArray;
        internal readonly ComputeKernel projectProbeCube;
        internal readonly ComputeKernel projectProbeArray;
        internal readonly ComputeKernel shadingLookup;
        internal readonly ComputeKernel preIntegratedSkin;

        internal readonly ComputeKernel contactShadow;

        internal readonly ComputeKernel globalIlluminationUploadPageTable;
        internal readonly ComputeKernel globalIlluminationUploadProbeStatic;
        internal readonly ComputeKernel globalIlluminationUploadSurfelState;
        internal readonly ComputeKernel globalIlluminationUploadVisibility;
        internal readonly ComputeKernel globalIlluminationSurfelRelight;
        internal readonly ComputeKernel globalIlluminationAverageClusters;
        internal readonly ComputeKernel globalIlluminationProbeGather;
        internal readonly ComputeKernel globalIlluminationSeamResolve;
        internal readonly ComputeKernel globalIlluminationSeamApply;
        internal readonly ComputeKernel globalIlluminationResolveShadowVisibility;
        internal readonly ComputeKernel globalIlluminationRelightReflection;
        internal readonly ComputeKernel rayTracingCopyPositionsFloat32;
        internal readonly ComputeKernel rayTracingCopyPositionsFloat16;
        internal readonly ComputeKernel rayTracingCopyIndices16;
        internal readonly ComputeKernel rayTracingCopyIndices32;
        internal readonly ComputeKernel globalIlluminationSweepRuntimeSurfels;
        internal readonly ComputeKernel momentFromDepth;
        internal readonly ComputeKernel momentBlurH;
        internal readonly ComputeKernel momentBlurV;

        internal readonly ComputeKernel occlusionTrace;
        internal readonly ComputeKernel occlusionSpatialX;
        internal readonly ComputeKernel occlusionSpatialY;
        internal readonly ComputeKernel occlusionSpatialAtrousHistory;
        internal readonly ComputeKernel occlusionSpatialAtrous;
        internal readonly ComputeKernel occlusionTemporal;
        internal readonly ComputeKernel occlusionUpsample;
        internal readonly ComputeKernel occlusionFinalize;

        internal readonly ComputeKernel ssrClearArgs;
        internal readonly ComputeKernel ssrClassify;
        internal readonly ComputeKernel ssrTrace;
        internal readonly ComputeKernel ssrResolve;
        internal readonly ComputeKernel ssrTemporal;
        internal readonly ComputeKernel ssrBilateral;
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
        internal readonly ComputeKernel ssrDebug;
#endif

        internal readonly ComputeKernel ssgiTrace;
        internal readonly ComputeKernel ssgiTemporal;
        internal readonly ComputeKernel ssgiSpatial;
        internal readonly ComputeKernel ssgiSpatialPoisson;
        internal readonly ComputeKernel ssgiUpsample;
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
        internal readonly ComputeKernel ssgiTraceDebug;
#endif

        internal readonly ComputeKernel colorPyramid;
        internal readonly ComputeKernel temporalColorMip;

        internal readonly ComputeKernel temporalAntiAliasing;
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
        internal readonly ComputeKernel temporalAntiAliasingDebug;
#endif
        internal readonly ComputeKernel stpSetup;
        internal readonly ComputeKernel stpPreTaa;
        internal readonly ComputeKernel stpTaa;
        internal readonly ComputeKernel stpSharpen;
        internal readonly ComputeKernel fsrClear;
        internal readonly ComputeKernel fsrPrepareInputs;
        internal readonly ComputeKernel fsrLumaPyramid;
        internal readonly ComputeKernel fsrFinalizeLuma;
        internal readonly ComputeKernel fsrShadingPyramid;
        internal readonly ComputeKernel fsrShadingChange;
        internal readonly ComputeKernel fsrPrepareReactivity;
        internal readonly ComputeKernel fsrLumaInstability;
        internal readonly ComputeKernel fsrAccumulate;
        internal readonly ComputeKernel fsrRcas;
        internal readonly ComputeKernel sgsrConvert;
        internal readonly ComputeKernel sgsrActivate;
        internal readonly ComputeKernel sgsrUpscale;
        internal readonly ComputeKernel sgsrSharpen;

        internal readonly ComputeKernel transmittanceLUT;
        internal readonly ComputeKernel multiScatteringLUT;
        internal readonly ComputeKernel skyViewLUT;
        internal readonly ComputeKernel aerialPerspectiveLUT;
        internal readonly ComputeKernel atmosphereCubemap;
        internal readonly ComputeKernel sunBuffer;
        internal readonly ComputeKernel atmosphereComposite;
        internal readonly ComputeKernel atmosphereSHProject;
        internal readonly ComputeKernel atmosphereSHReduce;
        internal readonly ComputeKernel previewStudioCubemap;
        internal readonly ComputeKernel previewSkyComposite;
        internal readonly ComputeKernel clearAtmosphereCubemap;

        internal readonly ComputeKernel fogScatterDensity;
        internal readonly ComputeKernel fogIntegrate;
        internal readonly ComputeKernel fogTemporal;
        internal readonly ComputeKernel volumetricCloud;
        internal readonly ComputeKernel fogComposite;

        internal readonly ComputeKernel bloomDownsample;
        internal readonly ComputeKernel bloomUpsample;
        internal readonly ComputeKernel exposureClear;
        internal readonly ComputeKernel exposureHistogram;
        internal readonly ComputeKernel exposureReduce;
        internal readonly ComputeKernel combineLut;

#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
        // Indexed by EDebugViewKernel.
        internal readonly ComputeKernel[] debugView;
#endif

        // Local keywords select kernel variants; a shader that is not assigned leaves its keywords default.
        internal readonly LocalKeyword taaReactiveMask;
        internal readonly LocalKeyword taaUpscaling;
        internal readonly LocalKeyword taaSharpen;
        internal readonly LocalKeyword stpReactiveMask;
        internal readonly LocalKeyword fsrReactiveMask;
        internal readonly LocalKeyword fsrSharpen;
        internal readonly LocalKeyword sgsrReactiveMask;
        internal readonly LocalKeyword shadowMomentRg;
        internal readonly LocalKeyword occlusionFullRes;
        internal readonly LocalKeyword occlusionHitDistance;
        internal readonly LocalKeyword contactSun;
        internal readonly LocalKeyword contactMask;
        internal readonly LocalKeyword ssrDirectResolve;
        internal readonly LocalKeyword ssrCaptureHit;
        internal readonly LocalKeyword ssgiCaptureDistance;
        internal readonly LocalKeyword ssgiOcclusion;
        internal readonly LocalKeyword fogCompositeFog;
        internal readonly LocalKeyword fogCompositeCloud;

        private const string Source = "GlobalSettings RuntimeShaders.";

        internal PipelineKernels(InfinityRenderPipelineRuntimeShaders shaders)
        {
            const string hiZ = Source + nameof(InfinityRenderPipelineRuntimeShaders.hiZShader);
            hiZClosest = ComputeKernel.Resolve(shaders.hiZShader, hiZ, "HiZ_Generation");
            hiZFurthest = ComputeKernel.Resolve(shaders.hiZShader, hiZ, "HiZ_FurthestGeneration");
            halfResDownsample = ComputeKernel.Resolve(shaders.halfResDownsampleShader, Source + nameof(InfinityRenderPipelineRuntimeShaders.halfResDownsampleShader), "HalfResDownsample");

            lightTileMask = ComputeKernel.Resolve(shaders.lightTileMaskShader, Source + nameof(InfinityRenderPipelineRuntimeShaders.lightTileMaskShader), "BuildTileMask");
            const string cookie = Source + nameof(InfinityRenderPipelineRuntimeShaders.lightCookieShader);
            cookieCopy2D = ComputeKernel.Resolve(shaders.lightCookieShader, cookie, "CookieCopy2D");
            cookieCubeToOctahedral = ComputeKernel.Resolve(shaders.lightCookieShader, cookie, "CookieCubeToOctahedral");
            cookieDownsample = ComputeKernel.Resolve(shaders.lightCookieShader, cookie, "CookieDownsample");
            const string cubeFilter = Source + nameof(InfinityRenderPipelineRuntimeShaders.cubeFilterShader);
            filterCubeToArray = ComputeKernel.Resolve(shaders.cubeFilterShader, cubeFilter, "FilterCubeToArray");
            projectProbeCube = ComputeKernel.Resolve(shaders.cubeFilterShader, cubeFilter, "ProjectProbeCube");
            projectProbeArray = ComputeKernel.Resolve(shaders.cubeFilterShader, cubeFilter, "ProjectProbeArray");
            filterArrayToArray = ComputeKernel.Resolve(shaders.cubeFilterShader, cubeFilter, "FilterArrayToArray");
            const string shadingLookupSource = Source + nameof(InfinityRenderPipelineRuntimeShaders.shadingLookupShader);
            shadingLookup = ComputeKernel.Resolve(shaders.shadingLookupShader, shadingLookupSource, "ShadingLookupDFG");
            preIntegratedSkin = ComputeKernel.Resolve(shaders.shadingLookupShader, shadingLookupSource, "PreIntegratedSkin");

            contactShadow = ComputeKernel.Resolve(shaders.contactShadowShader, Source + nameof(InfinityRenderPipelineRuntimeShaders.contactShadowShader), "ContactShadowCS");
            const string solve = Source + nameof(InfinityRenderPipelineRuntimeShaders.globalIlluminationSolveShader);
            globalIlluminationUploadPageTable = ComputeKernel.Resolve(shaders.globalIlluminationSolveShader, solve, "UploadPageTable");
            globalIlluminationUploadProbeStatic = ComputeKernel.Resolve(shaders.globalIlluminationSolveShader, solve, "UploadProbeStatic");
            globalIlluminationUploadSurfelState = ComputeKernel.Resolve(shaders.globalIlluminationSolveShader, solve, "UploadSurfelState");
            globalIlluminationUploadVisibility = ComputeKernel.Resolve(shaders.globalIlluminationSolveShader, solve, "UploadVisibility");
            globalIlluminationSurfelRelight = ComputeKernel.Resolve(shaders.globalIlluminationSolveShader, solve, "SurfelRelight");
            globalIlluminationAverageClusters = ComputeKernel.Resolve(shaders.globalIlluminationSolveShader, solve, "AverageClusters");
            globalIlluminationProbeGather = ComputeKernel.Resolve(shaders.globalIlluminationSolveShader, solve, "ProbeGather");
            globalIlluminationSeamResolve = ComputeKernel.Resolve(shaders.globalIlluminationSolveShader, solve, "SeamResolve");
            globalIlluminationSeamApply = ComputeKernel.Resolve(shaders.globalIlluminationSolveShader, solve, "SeamApply");
            globalIlluminationResolveShadowVisibility = ComputeKernel.Resolve(shaders.globalIlluminationSolveShader, solve, "ResolveShadowVisibility");
            globalIlluminationRelightReflection = ComputeKernel.Resolve(shaders.globalIlluminationSolveShader, solve, "RelightReflection");
            const string rayTracingGeometry = Source + nameof(InfinityRenderPipelineRuntimeShaders.rayTracingGeometryShader);
            rayTracingCopyPositionsFloat32 = ComputeKernel.Resolve(shaders.rayTracingGeometryShader, rayTracingGeometry, "CopyPositionsFloat32");
            rayTracingCopyPositionsFloat16 = ComputeKernel.Resolve(shaders.rayTracingGeometryShader, rayTracingGeometry, "CopyPositionsFloat16");
            rayTracingCopyIndices16 = ComputeKernel.Resolve(shaders.rayTracingGeometryShader, rayTracingGeometry, "CopyIndices16");
            rayTracingCopyIndices32 = ComputeKernel.Resolve(shaders.rayTracingGeometryShader, rayTracingGeometry, "CopyIndices32");
            globalIlluminationSweepRuntimeSurfels = ComputeKernel.Resolve(shaders.globalIlluminationSolveShader, solve, "SweepRuntimeSurfels");
            const string moment = Source + nameof(InfinityRenderPipelineRuntimeShaders.shadowMomentShader);
            momentFromDepth = ComputeKernel.Resolve(shaders.shadowMomentShader, moment, "MomentFromDepth");
            momentBlurH = ComputeKernel.Resolve(shaders.shadowMomentShader, moment, "MomentBlurH");
            momentBlurV = ComputeKernel.Resolve(shaders.shadowMomentShader, moment, "MomentBlurV");

            const string occlusion = Source + nameof(InfinityRenderPipelineRuntimeShaders.ssaoShader);
            occlusionTrace = ComputeKernel.Resolve(shaders.ssaoShader, occlusion, "OcclusionTrace");
            occlusionSpatialX = ComputeKernel.Resolve(shaders.ssaoShader, occlusion, "OcclusionSpatialX");
            occlusionSpatialY = ComputeKernel.Resolve(shaders.ssaoShader, occlusion, "OcclusionSpatialY");
            occlusionSpatialAtrousHistory = ComputeKernel.Resolve(shaders.ssaoShader, occlusion, "OcclusionSpatialAtrousHistory");
            occlusionSpatialAtrous = ComputeKernel.Resolve(shaders.ssaoShader, occlusion, "OcclusionSpatialAtrous");
            occlusionTemporal = ComputeKernel.Resolve(shaders.ssaoShader, occlusion, "OcclusionTemporal");
            occlusionUpsample = ComputeKernel.Resolve(shaders.ssaoShader, occlusion, "OcclusionUpsample");
            occlusionFinalize = ComputeKernel.Resolve(shaders.ssaoShader, occlusion, "OcclusionFinalize");

            const string ssr = Source + nameof(InfinityRenderPipelineRuntimeShaders.ssrShader);
            ssrClearArgs = ComputeKernel.Resolve(shaders.ssrShader, ssr, "SSRClearArgs");
            ssrClassify = ComputeKernel.Resolve(shaders.ssrShader, ssr, "SSRClassify");
            ssrTrace = ComputeKernel.Resolve(shaders.ssrShader, ssr, "SSRTrace");
            ssrResolve = ComputeKernel.Resolve(shaders.ssrShader, ssr, "SSRResolve");
            ssrTemporal = ComputeKernel.Resolve(shaders.ssrShader, ssr, "SSRTemporal");
            ssrBilateral = ComputeKernel.Resolve(shaders.ssrShader, ssr, "SSRBilateral");
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
            ssrDebug = ComputeKernel.Resolve(shaders.ssrShader, ssr, "SSRDebug");
#endif

            const string ssgi = Source + nameof(InfinityRenderPipelineRuntimeShaders.ssgiShader);
            ssgiTrace = ComputeKernel.Resolve(shaders.ssgiShader, ssgi, "SSGITrace");
            ssgiTemporal = ComputeKernel.Resolve(shaders.ssgiShader, ssgi, "SSGITemporal");
            ssgiSpatial = ComputeKernel.Resolve(shaders.ssgiShader, ssgi, "SSGISpatial");
            ssgiSpatialPoisson = ComputeKernel.Resolve(shaders.ssgiShader, ssgi, "SSGISpatialPoisson");
            ssgiUpsample = ComputeKernel.Resolve(shaders.ssgiShader, ssgi, "SSGIUpsample");
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
            ssgiTraceDebug = ComputeKernel.Resolve(shaders.ssgiShader, ssgi, "SSGITraceDebug");
#endif

            const string colorPyramidField = Source + nameof(InfinityRenderPipelineRuntimeShaders.colorPyramidShader);
            colorPyramid = ComputeKernel.Resolve(shaders.colorPyramidShader, colorPyramidField, "KMain");
            temporalColorMip = ComputeKernel.Resolve(shaders.colorPyramidShader, colorPyramidField, "TemporalColorMip");

            const string taa = Source + nameof(InfinityRenderPipelineRuntimeShaders.taaShader);
            temporalAntiAliasing = ComputeKernel.Resolve(shaders.taaShader, taa, "Main");
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
            temporalAntiAliasingDebug = ComputeKernel.Resolve(shaders.taaShader, taa, "MainDebug");
#endif

            const string temporalStp = Source + nameof(InfinityRenderPipelineRuntimeShaders.temporalStpShader);
            stpSetup = ComputeKernel.Resolve(shaders.temporalStpShader, temporalStp, "StpSetup");
            stpPreTaa = ComputeKernel.Resolve(shaders.temporalStpShader, temporalStp, "StpPreTaa");
            stpTaa = ComputeKernel.Resolve(shaders.temporalStpShader, temporalStp, "StpTaa");
            stpSharpen = ComputeKernel.Resolve(shaders.temporalStpShader, temporalStp, "StpSharpen");

            const string temporalFsr = Source + nameof(InfinityRenderPipelineRuntimeShaders.temporalFsrShader);
            fsrClear = ComputeKernel.Resolve(shaders.temporalFsrShader, temporalFsr, "FSR_Clear");
            fsrPrepareInputs = ComputeKernel.Resolve(shaders.temporalFsrShader, temporalFsr, "FSR_PrepareInputs");
            fsrLumaPyramid = ComputeKernel.Resolve(shaders.temporalFsrShader, temporalFsr, "FSR_LumaPyramid");
            fsrFinalizeLuma = ComputeKernel.Resolve(shaders.temporalFsrShader, temporalFsr, "FSR_FinalizeLuma");
            fsrShadingPyramid = ComputeKernel.Resolve(shaders.temporalFsrShader, temporalFsr, "FSR_ShadingPyramid");
            fsrShadingChange = ComputeKernel.Resolve(shaders.temporalFsrShader, temporalFsr, "FSR_ShadingChange");
            fsrPrepareReactivity = ComputeKernel.Resolve(shaders.temporalFsrShader, temporalFsr, "FSR_PrepareReactivity");
            fsrLumaInstability = ComputeKernel.Resolve(shaders.temporalFsrShader, temporalFsr, "FSR_LumaInstability");
            fsrAccumulate = ComputeKernel.Resolve(shaders.temporalFsrShader, temporalFsr, "FSR_Accumulate");
            fsrRcas = ComputeKernel.Resolve(shaders.temporalFsrShader, temporalFsr, "FSR_RCAS");

            const string temporalSgsr = Source + nameof(InfinityRenderPipelineRuntimeShaders.temporalSgsrShader);
            sgsrConvert = ComputeKernel.Resolve(shaders.temporalSgsrShader, temporalSgsr, "SGSR_Convert");
            sgsrActivate = ComputeKernel.Resolve(shaders.temporalSgsrShader, temporalSgsr, "SGSR_Activate");
            sgsrUpscale = ComputeKernel.Resolve(shaders.temporalSgsrShader, temporalSgsr, "SGSR_Upscale");
            sgsrSharpen = ComputeKernel.Resolve(shaders.temporalSgsrShader, temporalSgsr, "SGSR_Sharpen");

            const string atmosphere = Source + nameof(InfinityRenderPipelineRuntimeShaders.atmosphericLUTShader);
            transmittanceLUT = ComputeKernel.Resolve(shaders.atmosphericLUTShader, atmosphere, "TransmittanceLUT");
            multiScatteringLUT = ComputeKernel.Resolve(shaders.atmosphericLUTShader, atmosphere, "MultiScatteringLUT");
            skyViewLUT = ComputeKernel.Resolve(shaders.atmosphericLUTShader, atmosphere, "SkyViewLUT");
            aerialPerspectiveLUT = ComputeKernel.Resolve(shaders.atmosphericLUTShader, atmosphere, "AerialPerspectiveLUT");
            atmosphereCubemap = ComputeKernel.Resolve(shaders.atmosphericLUTShader, atmosphere, "AtmosphereCubemap");
            sunBuffer = ComputeKernel.Resolve(shaders.atmosphericLUTShader, atmosphere, "SunBuffer");
            atmosphereComposite = ComputeKernel.Resolve(shaders.atmosphericLUTShader, atmosphere, "AtmosphereComposite");
            atmosphereSHProject = ComputeKernel.Resolve(shaders.atmosphericLUTShader, atmosphere, "AtmosphereSHProject");
            atmosphereSHReduce = ComputeKernel.Resolve(shaders.atmosphericLUTShader, atmosphere, "AtmosphereSHReduce");
            previewStudioCubemap = ComputeKernel.Resolve(shaders.atmosphericLUTShader, atmosphere, "PreviewStudioCubemap");
            previewSkyComposite = ComputeKernel.Resolve(shaders.atmosphericLUTShader, atmosphere, "PreviewSkyComposite");
            clearAtmosphereCubemap = ComputeKernel.Resolve(shaders.atmosphericLUTShader, atmosphere, "ClearAtmosphereCubemap");

            const string fog = Source + nameof(InfinityRenderPipelineRuntimeShaders.volumetricFogShader);
            fogScatterDensity = ComputeKernel.Resolve(shaders.volumetricFogShader, fog, "ScatterDensity");
            fogIntegrate = ComputeKernel.Resolve(shaders.volumetricFogShader, fog, "Integrate");
            fogTemporal = ComputeKernel.Resolve(shaders.volumetricFogShader, fog, "Temporal");
            volumetricCloud = ComputeKernel.Resolve(shaders.volumetricCloudShader, Source + nameof(InfinityRenderPipelineRuntimeShaders.volumetricCloudShader), "VolumetricCloudCS");
            fogComposite = ComputeKernel.Resolve(shaders.fogCompositeShader, Source + nameof(InfinityRenderPipelineRuntimeShaders.fogCompositeShader), "FogComposite");

            const string post = Source + nameof(InfinityRenderPipelineRuntimeShaders.postProcessingShader);
            bloomDownsample = ComputeKernel.Resolve(shaders.postProcessingShader, post, "BloomDownsample");
            bloomUpsample = ComputeKernel.Resolve(shaders.postProcessingShader, post, "BloomUpsample");
            exposureClear = ComputeKernel.Resolve(shaders.postProcessingShader, post, "ExposureClear");
            exposureHistogram = ComputeKernel.Resolve(shaders.postProcessingShader, post, "ExposureHistogram");
            exposureReduce = ComputeKernel.Resolve(shaders.postProcessingShader, post, "ExposureReduce");
            combineLut = ComputeKernel.Resolve(shaders.combineLUTShader, Source + nameof(InfinityRenderPipelineRuntimeShaders.combineLUTShader), "MainCS");

#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
            const string debugViewShader = Source + nameof(InfinityRenderPipelineRuntimeShaders.debugViewShader);
            debugView = new ComputeKernel[]
            {
                ComputeKernel.Resolve(shaders.debugViewShader, debugViewShader, "DebugViewGBuffer"),
                ComputeKernel.Resolve(shaders.debugViewShader, debugViewShader, "DebugViewMotion"),
                ComputeKernel.Resolve(shaders.debugViewShader, debugViewShader, "DebugViewSceneColor"),
                ComputeKernel.Resolve(shaders.debugViewShader, debugViewShader, "DebugViewOptional"),
                ComputeKernel.Resolve(shaders.debugViewShader, debugViewShader, "DebugViewMissing"),
                ComputeKernel.Resolve(shaders.debugViewShader, debugViewShader, "DebugViewShadow"),
                ComputeKernel.Resolve(shaders.debugViewShader, debugViewShader, "DebugViewLightLoop"),
                ComputeKernel.Resolve(shaders.debugViewShader, debugViewShader, "DebugViewProbeAtlas"),
                ComputeKernel.Resolve(shaders.debugViewShader, debugViewShader, "DebugViewScreenSpaceRadiance"),
                ComputeKernel.Resolve(shaders.debugViewShader, debugViewShader, "DebugViewGlobalIllumination")
            };
#endif

            taaReactiveMask = Keyword(shaders.taaShader, "TAA_REACTIVE_MASK");
            taaUpscaling = Keyword(shaders.taaShader, "TAA_UPSCALING");
            taaSharpen = Keyword(shaders.taaShader, "TAA_SHARPEN");
            stpReactiveMask = Keyword(shaders.temporalStpShader, "STP_REACTIVE_MASK");
            fsrReactiveMask = Keyword(shaders.temporalFsrShader, "FSR_REACTIVE_MASK");
            fsrSharpen = Keyword(shaders.temporalFsrShader, "FSR_SHARPEN");
            sgsrReactiveMask = Keyword(shaders.temporalSgsrShader, "SGSR_REACTIVE_MASK");
            shadowMomentRg = Keyword(shaders.shadowMomentShader, "MOMENT_RG");
            occlusionFullRes = Keyword(shaders.ssaoShader, "AO_FULL_RES");
            occlusionHitDistance = Keyword(shaders.ssaoShader, "AO_HIT_DISTANCE");
            contactSun = Keyword(shaders.contactShadowShader, "CONTACT_SUN");
            contactMask = Keyword(shaders.contactShadowShader, "CONTACT_MASK");
            ssrDirectResolve = Keyword(shaders.ssrShader, "SSR_DIRECT_RESOLVE");
            ssrCaptureHit = Keyword(shaders.ssrShader, "SSR_CAPTURE_HIT");
            ssgiCaptureDistance = Keyword(shaders.ssgiShader, "SSGI_CAPTURE_DISTANCE");
            ssgiOcclusion = Keyword(shaders.ssgiShader, "SSGI_AMBIENT_OCCLUSION");
            fogCompositeFog = Keyword(shaders.fogCompositeShader, "FOG_COMPOSITE_FOG");
            fogCompositeCloud = Keyword(shaders.fogCompositeShader, "FOG_COMPOSITE_CLOUD");
        }

        private static LocalKeyword Keyword(ComputeShader shader, string name) => shader != null ? new LocalKeyword(shader, name) : default;

        // Kernels no feature gates record whenever their pass runs, so a missing one is a broken install.
        internal void RequireUngatedKernels()
        {
            Require(filterCubeToArray, filterArrayToArray, projectProbeCube, projectProbeArray, shadingLookup, preIntegratedSkin,
                transmittanceLUT, multiScatteringLUT, skyViewLUT, aerialPerspectiveLUT, atmosphereCubemap, sunBuffer,
                atmosphereComposite, atmosphereSHProject, atmosphereSHReduce, previewStudioCubemap, previewSkyComposite, combineLut);
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
            Require(debugView);
#endif
        }

        private static void Require(params ComputeKernel[] kernels)
        {
            foreach (ComputeKernel kernel in kernels)
            {
                if (!kernel.isValid)
                {
                    throw new InvalidOperationException("InfinityRP: " + kernel.missingReason);
                }
            }
        }
    }

    // Pass indices of the GlobalSettings blit material, resolved with the kernels. Every pass is required.
    internal readonly struct BlitShaderPasses
    {
        internal readonly int cameraMotion;
        internal readonly int finalOutput;
        internal readonly int postCombine;
        internal readonly int copyShadowDepthTile;
        internal readonly int translucentHalfDepth;
        internal readonly int translucentResolve;
        internal readonly int subsurfaceExtract;
        internal readonly int subsurfaceScatter;
#if UNITY_EDITOR
        internal readonly int sceneWireComposite;
#endif

        internal BlitShaderPasses(Material material)
        {
            cameraMotion = Find(material, "RasterCameraMotion");
            finalOutput = Find(material, "RasterFinalOutput");
            postCombine = Find(material, "RasterPostCombine");
            copyShadowDepthTile = Find(material, "RasterCopyShadowDepthTile");
            translucentHalfDepth = Find(material, "RasterTranslucentHalfDepth");
            translucentResolve = Find(material, "RasterTranslucentResolve");
            subsurfaceExtract = Find(material, "RasterSubsurfaceExtract");
            subsurfaceScatter = Find(material, "RasterSubsurfaceScatter");
#if UNITY_EDITOR
            sceneWireComposite = Find(material, "RasterSceneWireComposite");
#endif
        }

        private static int Find(Material material, string name)
        {
            int pass = material.FindPass(name);
            if (pass < 0)
            {
                throw new InvalidOperationException("InfinityRP: GlobalSettings RuntimeMaterials.blitMaterial has no pass " + name + ".");
            }
            return pass;
        }
    }
}
