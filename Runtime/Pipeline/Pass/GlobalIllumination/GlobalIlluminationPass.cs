using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.UnifiedRayTracing;
using InfinityTech.Component;
using InfinityTech.Core;
using InfinityTech.Core.Geometry;
using InfinityTech.Rendering.GPUResource;
using InfinityTech.Rendering.GlobalIllumination;
using InfinityTech.Rendering.LightPipeline;
using InfinityTech.Rendering.MaterialPipeline;
using InfinityTech.Rendering.MeshPipeline;
using InfinityTech.Rendering.RenderGraph;
using InfinityTech.Rendering.SceneModules;

namespace InfinityTech.Rendering.Pipeline
{
    internal static class GlobalIlluminationPassUtilityData
    {
        internal static readonly int GlobalIlluminationUniformID = Shader.PropertyToID("GlobalIlluminationUniform");
        internal static readonly int UploadCountID = Shader.PropertyToID("GlobalIlluminationUploadCount");
        internal static readonly int FrameIndexID = Shader.PropertyToID("GlobalIlluminationFrameIndex");
        internal static readonly int SRV_WorkListID = Shader.PropertyToID("SRV_GlobalIlluminationWorkList");
        internal static readonly int SRV_PagesID = Shader.PropertyToID("SRV_GlobalIlluminationPages");
        internal static readonly int SRV_BricksID = Shader.PropertyToID("SRV_GlobalIlluminationBricks");
        internal static readonly int SRV_SourcesID = Shader.PropertyToID("SRV_GlobalIlluminationSources");
        internal static readonly int SRV_DependenciesID = Shader.PropertyToID("SRV_GlobalIlluminationDependencies");
        internal static readonly int SRV_SurfelsID = Shader.PropertyToID("SRV_GlobalIlluminationSurfels");
        internal static readonly int SRV_RunsID = Shader.PropertyToID("SRV_GlobalIlluminationRuns");
        internal static readonly int SRV_SeamsID = Shader.PropertyToID("SRV_GlobalIlluminationSeams");
        internal static readonly int SRV_LightsID = Shader.PropertyToID("SRV_GlobalIlluminationLights");
        internal static readonly int SRV_SkySHID = Shader.PropertyToID("SRV_GlobalIlluminationSkySH");
        internal static readonly int SkyScaleID = Shader.PropertyToID("GlobalIlluminationSkyScale");
        internal static readonly int SkyRotationID = Shader.PropertyToID("GlobalIlluminationSkyRotation");
        internal static readonly int SRV_UploadPairsID = Shader.PropertyToID("SRV_GlobalIlluminationUploadPairs");
        internal static readonly int SRV_UploadWordsID = Shader.PropertyToID("SRV_GlobalIlluminationUploadWords");
        internal static readonly int SRV_UploadQuadsID = Shader.PropertyToID("SRV_GlobalIlluminationUploadQuads");
        internal static readonly int SRV_VisibilityWorkID = Shader.PropertyToID("SRV_GlobalIlluminationVisibilityWork");
        internal static readonly int UAV_SeamValuesID = Shader.PropertyToID("UAV_GlobalIlluminationSeamValues");
        internal static readonly int SRV_IndexID = Shader.PropertyToID("SRV_GlobalIlluminationIndex");
        internal static readonly int SRV_ShadowWorkID = Shader.PropertyToID("SRV_GlobalIlluminationShadowWork");
        internal static readonly int SRV_ShadowViewsID = Shader.PropertyToID("SRV_GlobalIlluminationShadowViews");
        internal static readonly int SRV_ShadowAtlasID = Shader.PropertyToID("SRV_GlobalIlluminationShadowAtlas");
        internal const string ShadowAtlasName = "GlobalIlluminationShadowAtlas";
        internal static readonly int SRV_CapturePointsID = Shader.PropertyToID("SRV_GlobalIlluminationCapturePoints");
        internal static readonly int CaptureFirstID = Shader.PropertyToID("GlobalIlluminationCaptureFirst");
        internal static readonly int CaptureTargetID = Shader.PropertyToID("GlobalIlluminationCaptureTarget");
        internal static readonly int SRV_ReflectionBindingsID = Shader.PropertyToID("SRV_GlobalIlluminationReflectionBindings");
        internal static readonly int SRV_ReflectionWorkID = Shader.PropertyToID("SRV_GlobalIlluminationReflectionWork");
        internal static readonly int ReflectionEntryID = Shader.PropertyToID("GlobalIlluminationReflectionEntry");
        internal static readonly int UAV_ReflectionID = Shader.PropertyToID("UAV_GlobalIlluminationReflection");
        internal static readonly int UAV_SurfelRuntimeID = Shader.PropertyToID("UAV_GlobalIlluminationSurfelRuntime");
        internal static readonly int UAV_SurfelsID = Shader.PropertyToID("UAV_GlobalIlluminationSurfels");
        internal static readonly int SRV_SweepWorkID = Shader.PropertyToID("SRV_GlobalIlluminationSweepWork");
        internal static readonly int SRV_CellRangesID = Shader.PropertyToID("SRV_GlobalIlluminationCellRanges");
        internal static readonly int SRV_TransportWorkID = Shader.PropertyToID("SRV_GlobalIlluminationTransportWork");
        internal static readonly int SRV_TransportStaticsID = Shader.PropertyToID("SRV_GlobalIlluminationTransportStatics");
        internal static readonly int SRV_SurfelClustersID = Shader.PropertyToID("SRV_GlobalIlluminationSurfelClusters");
        internal static readonly int UAV_SurfelClustersID = Shader.PropertyToID("UAV_GlobalIlluminationSurfelClusters");
        internal static readonly int SRV_CellWallsID = Shader.PropertyToID("SRV_GlobalIlluminationCellWalls");
        internal static readonly int UAV_SourcesID = Shader.PropertyToID("UAV_GlobalIlluminationSources");
        internal static readonly int TransportParamsID = Shader.PropertyToID("GlobalIlluminationTransportParams");
        // Cosine-weighted rays of a new runtime surfel's sky transfer.
        internal const int RuntimeSurfelSkyRays = 16;
        // Pool texture bindings in EGlobalIlluminationTexture order.
        internal static readonly int[] SRV_TextureIDs =
        {
            Shader.PropertyToID("SRV_GlobalIlluminationPageTable"),
            Shader.PropertyToID("SRV_ProbeRadianceRed"),
            Shader.PropertyToID("SRV_ProbeRadianceGreen"),
            Shader.PropertyToID("SRV_ProbeRadianceBlue"),
            Shader.PropertyToID("SRV_ProbeStatic"),
            Shader.PropertyToID("SRV_ProbeDepth"),
            Shader.PropertyToID("SRV_SurfelIncoming"),
            Shader.PropertyToID("SRV_SurfelAlbedo"),
            Shader.PropertyToID("SRV_SurfelEmissive"),
            Shader.PropertyToID("SRV_VisibilityCache"),
        };
        internal static readonly int[] UAV_TextureIDs =
        {
            Shader.PropertyToID("UAV_GlobalIlluminationPageTable"),
            Shader.PropertyToID("UAV_ProbeRadianceRed"),
            Shader.PropertyToID("UAV_ProbeRadianceGreen"),
            Shader.PropertyToID("UAV_ProbeRadianceBlue"),
            Shader.PropertyToID("UAV_ProbeStatic"),
            Shader.PropertyToID("UAV_ProbeDepth"),
            Shader.PropertyToID("UAV_SurfelIncoming"),
            Shader.PropertyToID("UAV_SurfelAlbedo"),
            Shader.PropertyToID("UAV_SurfelEmissive"),
            Shader.PropertyToID("UAV_VisibilityCache"),
        };
    }

    /// <summary>
    /// The global illumination solver of one frame, in the frame-scope graph after the ray tracing scene. It resolves what the
    /// module's staging depends on (the committed sky SH, the ray tracing environment), stages the module and records exactly
    /// the staged work: uploads of the residency and runs, the texture scatters, the Ray visibility refresh, the surfel
    /// relight with its clusters' means, the probe gather and the seam fix-up. The order follows the declared reads and writes (R18). A frame the
    /// module does not stage records nothing and publishes nothing.
    /// </summary>
    internal sealed class GlobalIlluminationPass
    {
        private readonly RGBuilder m_RGBuilder;
        private readonly InfinityRenderPipelineResources m_Resources;
        private readonly InfinityRayTracingEnvironment m_RayTracing;
        // What the module reads when the asset has ray tracing off.
        private readonly List<(BoundingBox box, bool cookedGeometry, bool changesSources)> m_NoMaterialEdits = new List<(BoundingBox, bool, bool)>(0);
        private readonly AtmosphereSharedCache m_Atmosphere;
        private readonly MeshPassId m_OccluderPass;
        // The ShadowMap producer's per-frame scratch: the mesh views of its light views and the native occluders it draws.
        private readonly MeshViewDesc[] m_ShadowViewDescs = new MeshViewDesc[GlobalIlluminationModule.MaxShadowViews];
        private readonly RGMeshViewHandle[] m_ShadowViewsHandle = new RGMeshViewHandle[GlobalIlluminationModule.MaxShadowViews];
        private readonly Plane[] m_ShadowPlanes = new Plane[6];
        private readonly List<(Renderer renderer, Material material, int submesh, int pass)> m_NativeDraws = new List<(Renderer, Material, int, int)>(64);
        private readonly List<Material> m_SharedMaterials = new List<Material>(8);
        // One property block per capture draw (its first point), kept across frames up to the most draws one frame took.
        private readonly List<MaterialPropertyBlock> m_CaptureProperties = new List<MaterialPropertyBlock>(8);
        // The relit reflection cubes of this frame's work entries.
        private readonly RGTextureHandle[] m_ReflectionTargetsHandle = new RGTextureHandle[GlobalIlluminationCapacity.MaxResidentReflections];
        // Selects level 0 of every occluder whatever its size or place, as the bake and the Ray producer see it (one occluder set).
        private static readonly MeshLODProjection s_ShadowLod = new MeshLODProjection { origin = float3.zero, scale = 1e6f, bias = 1.0f, orthographic = true };

        /// <param name="occluderPass">The mesh pass of global illumination's occluders (the ShadowMap producer draws it).</param>
        /// <param name="enabled">The asset's light probe system is Global Illumination: the solver's kernels are then required.</param>
        internal GlobalIlluminationPass(RGBuilder graph, InfinityRenderPipelineResources resources, InfinityRayTracingEnvironment rayTracing, AtmosphereSharedCache atmosphere,
            MeshPassId occluderPass, bool enabled)
        {
            m_RGBuilder = graph;
            m_Resources = resources;
            m_RayTracing = rayTracing;
            m_Atmosphere = atmosphere;
            m_OccluderPass = occluderPass;
            if (enabled)
            {
                PipelineKernels kernels = resources.kernels;
                ThrowIfMissing(kernels.globalIlluminationUploadPageTable);
                ThrowIfMissing(kernels.globalIlluminationUploadProbeStatic);
                ThrowIfMissing(kernels.globalIlluminationUploadSurfelState);
                ThrowIfMissing(kernels.globalIlluminationUploadVisibility);
                ThrowIfMissing(kernels.globalIlluminationSurfelRelight);
                ThrowIfMissing(kernels.globalIlluminationAverageClusters);
                ThrowIfMissing(kernels.globalIlluminationProbeGather);
                ThrowIfMissing(kernels.globalIlluminationSeamResolve);
                ThrowIfMissing(kernels.globalIlluminationSeamApply);
                ThrowIfMissing(kernels.globalIlluminationResolveShadowVisibility);
                ThrowIfMissing(kernels.globalIlluminationRelightReflection);
                ThrowIfMissing(kernels.globalIlluminationSweepRuntimeSurfels);
            }
        }

        private static void ThrowIfMissing(in ComputeKernel kernel)
        {
            if (!kernel.isValid)
            {
                throw new InvalidOperationException("InfinityRP: the light probe system is Global Illumination, but its solver is unavailable: " + kernel.missingReason);
            }
        }

        private struct GlobalIlluminationUploadPassData
        {
            public GlobalIlluminationModule module;
            public GraphicsBuffer pages, dependencies, runs, lights, surfels, index, bricks, sources, seams;
            public GraphicsBuffer uploadPairs, uploadWords, uploadQuads, uploadSurfelQuads, uploadVisibilityQuads, uploadBrickSlots;
            public GraphicsBuffer workChunks, workBricks, workSeams, visibilityWork, shadowWork, shadowViews, capturePoints;
            public GraphicsBuffer reflectionBindings, reflectionWork;
            public GraphicsBuffer cellRanges, surfelRuntime, surfelClusters, cellWalls, transportWork, transportStatics, sweepWork, workClusters;
        }

        private struct GlobalIlluminationComputePassData
        {
            public RGConstantsHandle uniformHandle;
            public ComputeKernel kernel;
            // The scatter pass's kernels.
            public ComputeKernel uploadPageTable, uploadProbeStatic, uploadSurfelState, uploadVisibility;
            public int dispatchX, dispatchY, count;
            public bool resolve;
            public RGBufferHandle workListHandle, pagesHandle, bricksHandle, sourcesHandle, dependenciesHandle, surfelsHandle, runsHandle, seamsHandle, lightsHandle, skyHandle;
            public RGBufferHandle uploadPairsHandle, uploadWordsHandle, uploadQuadsHandle, uploadSurfelQuadsHandle, uploadVisibilityQuadsHandle, seamValuesHandle;
            public int pairCount, brickUploadCount, surfelUploadCount, visibilityUploadCount;
            // The active Sky Light's diffuse scale and yaw (sin, cos), as the cameras apply them.
            public Vector4 skyScale, skyRotation;
            public RGTextureHandle pageTableHandle, probeRedHandle, probeGreenHandle, probeBlueHandle, probeStaticHandle, probeDepthHandle;
            public RGTextureHandle surfelIncomingHandle, surfelAlbedoHandle, surfelEmissiveHandle, visibilityCacheHandle;
            public RGBufferHandle surfelRuntimeHandle, surfelClustersHandle;
        }

        private struct GlobalIlluminationVisibilityPassData
        {
            public IRayTracingShader shader;
            public IRayTracingAccelStruct accel;
            public GraphicsBuffer traceScratch;
            public RGConstantsHandle uniformHandle;
            public RGBufferHandle pagesHandle, surfelsHandle, lightsHandle, workHandle, instancesHandle;
            public RGTextureHandle visibilityCacheHandle;
            public int width, height, frameIndex;
        }

        internal struct GlobalIlluminationShadowPassData
        {
            public int viewCount, resolution;
            public Matrix4x4[] shadowMatrices;
            public Vector4[] casterLights;
            public RGMeshDrawListHandle[] meshDrawListsHandle;
            public int[] nativeFirst, nativeCount;
            public Renderer[] nativeRenderers;
            public Material[] nativeMaterials;
            public int[] nativeSubmeshes, nativePasses;
        }

        private struct GlobalIlluminationCapturePassData
        {
            public int drawCount;
            public Vector4 target;
            public Material[] materials;
            public int[] passes, counts;
            public MaterialPropertyBlock[] properties;
            public RGBufferHandle pointsHandle, surfelsHandle;
        }

        private struct GlobalIlluminationReflectionPassData
        {
            public ComputeKernel kernel;
            public int count, groups;
            public Vector4 skyScale, skyRotation;
            public RGBufferHandle workHandle, bindingsHandle, pagesHandle, dependenciesHandle, skyHandle;
            public RGTextureHandle surfelIncomingHandle, surfelAlbedoHandle, surfelEmissiveHandle;
            public RGTextureHandle[] targetsHandle;
        }

        private struct GlobalIlluminationShadowResolvePassData
        {
            public ComputeKernel kernel;
            public int width, height;
            public RGBufferHandle workHandle, viewsHandle, pagesHandle, surfelsHandle, lightsHandle;
            public RGTextureHandle atlasHandle, visibilityCacheHandle;
        }

        internal void Record(in FrameScopeContext context, CommandBuffer cmdBuffer)
        {
            GlobalIlluminationModule module = context.sceneWorld.globalIllumination;
            if (!module.enabled)
            {
                return;
            }
            // The solver reads the sky the cameras committed last (one frame behind them); none exists in a pipeline's first
            // frames, and the module then stages nothing.
            SkyLightState sky = context.sceneWorld.skyLights.ResolveActive(out SkyLight skyLight) ? SkyLightState.FromComponent(skyLight) : SkyLightState.Default;
            bool skyCommitted = m_Atmosphere.TryGetCommittedSkySH(sky.usesCubemapSource, out BufferHandle skyBufferHandle);
            Color skyDiffuse = sky.ResolveDiffuseScale();
            var skyScale = new Vector4(skyDiffuse.r, skyDiffuse.g, skyDiffuse.b, 0.0f);
            var skyRotation = new Vector4(Mathf.Sin(sky.rotationRadians), Mathf.Cos(sky.rotationRadians), 0.0f, 0.0f);
            InfinityRayTracingEnvironment environment = m_RayTracing;
            // Runtime transport also needs its shader: without it the environment is not ready for this module.
            bool hardwareRayTracingReady = environment != null && environment.IsReady && environment.BackendKind == ERayTracingBackend.Hardware
                && environment.GlobalIlluminationVisibilityShader != null && (!module.runtimeTransport || environment.GlobalIlluminationTransportShader != null);
            // RayTracingScenePass records the scene and its instance table only when the environment holds instances.
            bool raySceneBuilt = hardwareRayTracingReady && environment.InstanceCount > 0;
            module.StageFrame(context.frame, context.interestPoints, context.sceneWorld.lights, context.sceneWorld.meshes, context.sceneWorld.natives, skyCommitted,
                hardwareRayTracingReady, raySceneBuilt, environment != null ? environment.MaterialEdits : m_NoMaterialEdits);
            if (!module.frameBuilt)
            {
                return;
            }
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
            if (context.replay)
            {
                using var scope = new ProfilingScope(cmdBuffer, ProfilingSampler.Get(EPipelineProfileId.CopyReplayInputs));
                module.PrepareReplay(cmdBuffer);
            }
#endif
            using var featureScope = m_RGBuilder.Profile(ProfilingSampler.Get(EFeatureProfileId.GlobalIllumination));
            GlobalIlluminationPools pools = module.pools;
            GlobalIlluminationUniform uniform = module.ResolveUniform();

            RGBufferHandle Import(EGlobalIlluminationBuffer buffer, out GraphicsBuffer graphicsBuffer)
            {
                BufferHandle handle = pools.AcquireBuffer(buffer);
                graphicsBuffer = handle.buffer;
                return m_RGBuilder.ImportBuffer(handle);
            }
            RGBufferHandle ImportSized(EGlobalIlluminationBuffer buffer, int count, int stride, out GraphicsBuffer graphicsBuffer)
            {
                BufferHandle handle = pools.AcquireBuffer(buffer, count, stride);
                graphicsBuffer = handle.buffer;
                return m_RGBuilder.ImportBuffer(handle);
            }
            RGTextureHandle ImportTexture(EGlobalIlluminationTexture texture) => m_RGBuilder.ImportTexture(pools.AcquireTexture(texture, out _));

            RGBufferHandle pagesHandle = Import(EGlobalIlluminationBuffer.Pages, out GraphicsBuffer pages);
            RGBufferHandle indexHandle = Import(EGlobalIlluminationBuffer.Index, out GraphicsBuffer index);
            RGBufferHandle bricksHandle = Import(EGlobalIlluminationBuffer.Bricks, out GraphicsBuffer bricks);
            RGBufferHandle sourcesHandle = Import(EGlobalIlluminationBuffer.Sources, out GraphicsBuffer sources);
            RGBufferHandle dependenciesHandle = Import(EGlobalIlluminationBuffer.Dependencies, out GraphicsBuffer dependencies);
            RGBufferHandle surfelsHandle = Import(EGlobalIlluminationBuffer.Surfels, out GraphicsBuffer surfels);
            RGBufferHandle runsHandle = Import(EGlobalIlluminationBuffer.Runs, out GraphicsBuffer runs);
            RGBufferHandle seamsHandle = Import(EGlobalIlluminationBuffer.Seams, out GraphicsBuffer seams);
            RGBufferHandle reflectionBindingsHandle = Import(EGlobalIlluminationBuffer.ReflectionBindings, out GraphicsBuffer reflectionBindings);
            RGBufferHandle cellRangesHandle = Import(EGlobalIlluminationBuffer.CellRanges, out GraphicsBuffer cellRanges);
            RGBufferHandle surfelRuntimeHandle = Import(EGlobalIlluminationBuffer.SurfelRuntime, out GraphicsBuffer surfelRuntime);
            RGBufferHandle surfelClustersHandle = Import(EGlobalIlluminationBuffer.SurfelClusters, out GraphicsBuffer surfelClusters);
            RGBufferHandle cellWallsHandle = Import(EGlobalIlluminationBuffer.CellWalls, out GraphicsBuffer cellWalls);
            RGBufferHandle lightsHandle = ImportSized(EGlobalIlluminationBuffer.Lights, module.lightRecords.Length, UnsafeStride<LightRecord>(), out GraphicsBuffer lights);
            RGBufferHandle uploadPairsHandle = ImportSized(EGlobalIlluminationBuffer.UploadPairs, module.pageTablePairs.Length, 8, out GraphicsBuffer uploadPairs);
            RGBufferHandle uploadWordsHandle = ImportSized(EGlobalIlluminationBuffer.UploadWords, module.probeStaticWords.Length, 4, out GraphicsBuffer uploadWords);
            RGBufferHandle uploadQuadsHandle = ImportSized(EGlobalIlluminationBuffer.UploadQuads, module.probeDepthQuads.Length, 16, out GraphicsBuffer uploadQuads);
            RGBufferHandle uploadSurfelQuadsHandle = ImportSized(EGlobalIlluminationBuffer.UploadSurfelQuads, module.surfelStateQuads.Length, 16, out GraphicsBuffer uploadSurfelQuads);
            RGBufferHandle uploadVisibilityQuadsHandle = ImportSized(EGlobalIlluminationBuffer.UploadVisibilityQuads, module.visibilityQuads.Length, 16, out GraphicsBuffer uploadVisibilityQuads);
            RGBufferHandle uploadBrickSlotsHandle = ImportSized(EGlobalIlluminationBuffer.UploadBrickSlots, module.brickUploadSlots.Length, 4, out GraphicsBuffer uploadBrickSlots);
            RGBufferHandle workChunksHandle = ImportSized(EGlobalIlluminationBuffer.WorkRelightChunks, module.relightChunks.Length, 4, out GraphicsBuffer workChunks);
            RGBufferHandle workClustersHandle = ImportSized(EGlobalIlluminationBuffer.WorkClusters, module.clusterChunks.Length, 4, out GraphicsBuffer workClusters);
            RGBufferHandle workBricksHandle = ImportSized(EGlobalIlluminationBuffer.WorkBricks, module.gatherBricks.Length, 4, out GraphicsBuffer workBricks);
            RGBufferHandle workSeamsHandle = ImportSized(EGlobalIlluminationBuffer.WorkSeams, module.seamIndices.Length, 4, out GraphicsBuffer workSeams);
            RGBufferHandle visibilityWorkHandle = ImportSized(EGlobalIlluminationBuffer.VisibilityWork, module.visibilityWork.Length, 16, out GraphicsBuffer visibilityWork);
            RGBufferHandle shadowWorkHandle = ImportSized(EGlobalIlluminationBuffer.ShadowWork, module.shadowWork.Length, 16, out GraphicsBuffer shadowWork);
            RGBufferHandle shadowViewsHandle = ImportSized(EGlobalIlluminationBuffer.ShadowViews, module.shadowViews.Length, UnsafeStride<GlobalIlluminationShadowView>(), out GraphicsBuffer shadowViews);
            RGBufferHandle capturePointsHandle = ImportSized(EGlobalIlluminationBuffer.CapturePoints, module.capturePoints.Length, 16, out GraphicsBuffer capturePoints);
            RGBufferHandle reflectionWorkHandle = ImportSized(EGlobalIlluminationBuffer.ReflectionWork, module.reflectionWork.Length, 16, out GraphicsBuffer reflectionWork);
            RGBufferHandle transportWorkHandle = ImportSized(EGlobalIlluminationBuffer.TransportWork, module.transportWork.Length, 16, out GraphicsBuffer transportWork);
            RGBufferHandle transportStaticsHandle = ImportSized(EGlobalIlluminationBuffer.TransportStatics, module.transportStatics.Length, 4, out GraphicsBuffer transportStatics);
            RGBufferHandle sweepWorkHandle = ImportSized(EGlobalIlluminationBuffer.SweepWork, module.sweepWork.Length, 16, out GraphicsBuffer sweepWork);
            RGBufferHandle seamValuesHandle = ImportSized(EGlobalIlluminationBuffer.SeamValues, module.seamIndices.Length * 3, 16, out _);
            RGBufferHandle skyHandle = m_RGBuilder.ImportBuffer(skyBufferHandle);

            RGTextureHandle pageTableHandle = ImportTexture(EGlobalIlluminationTexture.PageTable);
            RGTextureHandle probeRedHandle = ImportTexture(EGlobalIlluminationTexture.ProbeRadianceRed);
            RGTextureHandle probeGreenHandle = ImportTexture(EGlobalIlluminationTexture.ProbeRadianceGreen);
            RGTextureHandle probeBlueHandle = ImportTexture(EGlobalIlluminationTexture.ProbeRadianceBlue);
            RGTextureHandle probeStaticHandle = ImportTexture(EGlobalIlluminationTexture.ProbeStatic);
            RGTextureHandle probeDepthHandle = ImportTexture(EGlobalIlluminationTexture.ProbeDepth);
            RGTextureHandle surfelIncomingHandle = ImportTexture(EGlobalIlluminationTexture.SurfelIncoming);
            RGTextureHandle surfelAlbedoHandle = ImportTexture(EGlobalIlluminationTexture.SurfelAlbedo);
            RGTextureHandle surfelEmissiveHandle = ImportTexture(EGlobalIlluminationTexture.SurfelEmissive);
            RGTextureHandle visibilityCacheHandle = ImportTexture(EGlobalIlluminationTexture.VisibilityCache);

            // 1. Uploads.
            {
                RGTransferPassHandle<GlobalIlluminationUploadPassData> passHandle = m_RGBuilder.AddTransferPass<GlobalIlluminationUploadPassData>(PipelineProfiles.Get(CustomSamplerId.UploadGlobalIllumination));
                ref GlobalIlluminationUploadPassData passData = ref passHandle.GetPassData();
                passData = new GlobalIlluminationUploadPassData
                {
                    module = module, pages = pages, dependencies = dependencies, runs = runs, lights = lights, surfels = surfels, index = index, bricks = bricks,
                    sources = sources, seams = seams, uploadPairs = uploadPairs, uploadWords = uploadWords, uploadQuads = uploadQuads, uploadSurfelQuads = uploadSurfelQuads,
                    uploadVisibilityQuads = uploadVisibilityQuads, uploadBrickSlots = uploadBrickSlots, workChunks = workChunks, workBricks = workBricks,
                    workSeams = workSeams, visibilityWork = visibilityWork, shadowWork = shadowWork, shadowViews = shadowViews, capturePoints = capturePoints,
                    reflectionBindings = reflectionBindings, reflectionWork = reflectionWork,
                    cellRanges = cellRanges, surfelRuntime = surfelRuntime, transportWork = transportWork, transportStatics = transportStatics,
                    sweepWork = sweepWork, surfelClusters = surfelClusters, cellWalls = cellWalls, workClusters = workClusters,
                };
                pagesHandle = passHandle.WriteBuffer(pagesHandle);
                indexHandle = passHandle.WriteBuffer(indexHandle);
                bricksHandle = passHandle.WriteBuffer(bricksHandle);
                sourcesHandle = passHandle.WriteBuffer(sourcesHandle);
                dependenciesHandle = passHandle.WriteBuffer(dependenciesHandle);
                surfelsHandle = passHandle.WriteBuffer(surfelsHandle);
                runsHandle = passHandle.WriteBuffer(runsHandle);
                seamsHandle = passHandle.WriteBuffer(seamsHandle);
                lightsHandle = passHandle.WriteBuffer(lightsHandle);
                uploadPairsHandle = passHandle.WriteBuffer(uploadPairsHandle);
                uploadWordsHandle = passHandle.WriteBuffer(uploadWordsHandle);
                uploadQuadsHandle = passHandle.WriteBuffer(uploadQuadsHandle);
                uploadSurfelQuadsHandle = passHandle.WriteBuffer(uploadSurfelQuadsHandle);
                uploadVisibilityQuadsHandle = passHandle.WriteBuffer(uploadVisibilityQuadsHandle);
                uploadBrickSlotsHandle = passHandle.WriteBuffer(uploadBrickSlotsHandle);
                workChunksHandle = passHandle.WriteBuffer(workChunksHandle);
                workBricksHandle = passHandle.WriteBuffer(workBricksHandle);
                workSeamsHandle = passHandle.WriteBuffer(workSeamsHandle);
                visibilityWorkHandle = passHandle.WriteBuffer(visibilityWorkHandle);
                shadowWorkHandle = passHandle.WriteBuffer(shadowWorkHandle);
                shadowViewsHandle = passHandle.WriteBuffer(shadowViewsHandle);
                capturePointsHandle = passHandle.WriteBuffer(capturePointsHandle);
                reflectionBindingsHandle = passHandle.WriteBuffer(reflectionBindingsHandle);
                reflectionWorkHandle = passHandle.WriteBuffer(reflectionWorkHandle);
                cellRangesHandle = passHandle.WriteBuffer(cellRangesHandle);
                surfelRuntimeHandle = passHandle.WriteBuffer(surfelRuntimeHandle);
                transportWorkHandle = passHandle.WriteBuffer(transportWorkHandle);
                transportStaticsHandle = passHandle.WriteBuffer(transportStaticsHandle);
                surfelClustersHandle = passHandle.WriteBuffer(surfelClustersHandle);
                cellWallsHandle = passHandle.WriteBuffer(cellWallsHandle);
                workClustersHandle = passHandle.WriteBuffer(workClustersHandle);
                sweepWorkHandle = passHandle.WriteBuffer(sweepWorkHandle);
                passHandle.EnablePassCulling(false);
                passHandle.SetExecuteFunc((in GlobalIlluminationUploadPassData data, in RGTransferEncoder commands) =>
                {
                    GlobalIlluminationModule source = data.module;
                    commands.SetBufferData(data.pages, source.pageRecords);
                    commands.SetBufferData(data.dependencies, source.dependencySlots);
                    commands.SetBufferData(data.runs, source.runRecords);
                    SetIfAny(commands, data.lights, source.lightRecords);
                    SetRanges(commands, data.surfels, source.surfelUploads, source.surfelRanges);
                    SetRanges(commands, data.index, source.indexUploads, source.indexRanges);
                    SetRanges(commands, data.bricks, source.brickUploads, source.brickRanges);
                    SetRanges(commands, data.sources, source.sourceUploads, source.sourceRanges);
                    SetRanges(commands, data.seams, source.seamUploads, source.seamRanges);
                    SetIfAny(commands, data.uploadPairs, source.pageTablePairs);
                    SetIfAny(commands, data.uploadWords, source.probeStaticWords);
                    SetIfAny(commands, data.uploadQuads, source.probeDepthQuads);
                    SetIfAny(commands, data.uploadSurfelQuads, source.surfelStateQuads);
                    SetIfAny(commands, data.uploadVisibilityQuads, source.visibilityQuads);
                    SetIfAny(commands, data.uploadBrickSlots, source.brickUploadSlots);
                    SetIfAny(commands, data.workChunks, source.relightChunks);
                    SetIfAny(commands, data.workBricks, source.gatherBricks);
                    SetIfAny(commands, data.workSeams, source.seamIndices);
                    SetIfAny(commands, data.visibilityWork, source.visibilityWork);
                    SetIfAny(commands, data.shadowWork, source.shadowWork);
                    SetIfAny(commands, data.shadowViews, source.shadowViews);
                    SetIfAny(commands, data.capturePoints, source.capturePoints);
                    SetRanges(commands, data.reflectionBindings, source.reflectionBindingUploads, source.reflectionBindingRanges);
                    SetIfAny(commands, data.reflectionWork, source.reflectionWork);
                    SetRanges(commands, data.cellRanges, source.cellRangeUploads, source.cellRangeRanges);
                    // Entering pages' runtime slots start free (each range reads the zero block from its start).
                    SetRanges(commands, data.surfelRuntime, source.runtimeSlotZeros, source.runtimeSlotRanges);
                    SetIfAny(commands, data.transportWork, source.transportWork);
                    SetIfAny(commands, data.transportStatics, source.transportStatics);
                    SetRanges(commands, data.surfelClusters, source.clusterUploads, source.clusterRanges);
                    SetRanges(commands, data.cellWalls, source.cellWallUploads, source.cellWallRanges);
                    SetIfAny(commands, data.workClusters, source.clusterChunks);
                    SetIfAny(commands, data.sweepWork, source.sweepWork);
                });
            }

            PipelineKernels kernels = m_Resources.kernels;

            // 2. Texture scatters: page table, new bricks' statics, entered surfels' state, cooked visibility values.
            {
                RGComputePassHandle<GlobalIlluminationComputePassData> passHandle = m_RGBuilder.AddComputePass<GlobalIlluminationComputePassData>(PipelineProfiles.Get(CustomSamplerId.ComputeGlobalIlluminationScatter));
                ref GlobalIlluminationComputePassData passData = ref passHandle.GetPassData();
                passData.uniformHandle = passHandle.WriteConstants(uniform);
                passData.pairCount = module.pageTablePairs.Length;
                passData.brickUploadCount = module.brickUploadSlots.Length;
                passData.surfelUploadCount = module.surfelStateQuads.Length;
                passData.visibilityUploadCount = module.visibilityQuads.Length;
                passData.uploadPairsHandle = passHandle.ReadBuffer(uploadPairsHandle);
                passData.uploadWordsHandle = passHandle.ReadBuffer(uploadWordsHandle);
                passData.uploadQuadsHandle = passHandle.ReadBuffer(uploadQuadsHandle);
                passData.uploadSurfelQuadsHandle = passHandle.ReadBuffer(uploadSurfelQuadsHandle);
                passData.uploadVisibilityQuadsHandle = passHandle.ReadBuffer(uploadVisibilityQuadsHandle);
                passData.workListHandle = passHandle.ReadBuffer(uploadBrickSlotsHandle);
                passData.pageTableHandle = pageTableHandle = passHandle.WriteTexture(pageTableHandle);
                passData.probeStaticHandle = probeStaticHandle = passHandle.WriteTexture(probeStaticHandle);
                passData.probeDepthHandle = probeDepthHandle = passHandle.WriteTexture(probeDepthHandle);
                passData.probeRedHandle = probeRedHandle = passHandle.WriteTexture(probeRedHandle);
                passData.probeGreenHandle = probeGreenHandle = passHandle.WriteTexture(probeGreenHandle);
                passData.probeBlueHandle = probeBlueHandle = passHandle.WriteTexture(probeBlueHandle);
                passData.surfelIncomingHandle = surfelIncomingHandle = passHandle.WriteTexture(surfelIncomingHandle);
                passData.surfelAlbedoHandle = surfelAlbedoHandle = passHandle.WriteTexture(surfelAlbedoHandle);
                passData.surfelEmissiveHandle = surfelEmissiveHandle = passHandle.WriteTexture(surfelEmissiveHandle);
                passData.visibilityCacheHandle = visibilityCacheHandle = passHandle.WriteTexture(visibilityCacheHandle);
                passData.kernel = kernels.globalIlluminationUploadPageTable;
                passData.uploadPageTable = kernels.globalIlluminationUploadPageTable;
                passData.uploadProbeStatic = kernels.globalIlluminationUploadProbeStatic;
                passData.uploadSurfelState = kernels.globalIlluminationUploadSurfelState;
                passData.uploadVisibility = kernels.globalIlluminationUploadVisibility;
                passHandle.EnablePassCulling(false);
                passHandle.SetExecuteFunc((in GlobalIlluminationComputePassData data, in RGComputeEncoder commands) =>
                {
                    ComputeShader shader = data.kernel.shader;
                    commands.SetComputeConstantBufferParam(shader, GlobalIlluminationPassUtilityData.GlobalIlluminationUniformID, data.uniformHandle);
                    if (data.pairCount > 0)
                    {
                        ComputeKernel kernel = data.uploadPageTable;
                        commands.SetComputeIntParam(shader, GlobalIlluminationPassUtilityData.UploadCountID, data.pairCount);
                        commands.SetComputeBufferParam(shader, kernel.index, GlobalIlluminationPassUtilityData.SRV_UploadPairsID, data.uploadPairsHandle);
                        BindTexture(commands, shader, kernel.index, EGlobalIlluminationTexture.PageTable, data.pageTableHandle, true);
                        DispatchList(commands, kernel, data.pairCount);
                    }
                    if (data.brickUploadCount > 0)
                    {
                        ComputeKernel kernel = data.uploadProbeStatic;
                        commands.SetComputeBufferParam(shader, kernel.index, GlobalIlluminationPassUtilityData.SRV_WorkListID, data.workListHandle);
                        commands.SetComputeBufferParam(shader, kernel.index, GlobalIlluminationPassUtilityData.SRV_UploadWordsID, data.uploadWordsHandle);
                        commands.SetComputeBufferParam(shader, kernel.index, GlobalIlluminationPassUtilityData.SRV_UploadQuadsID, data.uploadQuadsHandle);
                        BindTexture(commands, shader, kernel.index, EGlobalIlluminationTexture.ProbeStatic, data.probeStaticHandle, true);
                        BindTexture(commands, shader, kernel.index, EGlobalIlluminationTexture.ProbeDepth, data.probeDepthHandle, true);
                        BindTexture(commands, shader, kernel.index, EGlobalIlluminationTexture.ProbeRadianceRed, data.probeRedHandle, true);
                        BindTexture(commands, shader, kernel.index, EGlobalIlluminationTexture.ProbeRadianceGreen, data.probeGreenHandle, true);
                        BindTexture(commands, shader, kernel.index, EGlobalIlluminationTexture.ProbeRadianceBlue, data.probeBlueHandle, true);
                        commands.DispatchCompute(shader, kernel.index, data.brickUploadCount, 1, 1);
                    }
                    if (data.surfelUploadCount > 0)
                    {
                        ComputeKernel kernel = data.uploadSurfelState;
                        commands.SetComputeIntParam(shader, GlobalIlluminationPassUtilityData.UploadCountID, data.surfelUploadCount);
                        commands.SetComputeBufferParam(shader, kernel.index, GlobalIlluminationPassUtilityData.SRV_UploadQuadsID, data.uploadSurfelQuadsHandle);
                        BindTexture(commands, shader, kernel.index, EGlobalIlluminationTexture.SurfelAlbedo, data.surfelAlbedoHandle, true);
                        BindTexture(commands, shader, kernel.index, EGlobalIlluminationTexture.SurfelEmissive, data.surfelEmissiveHandle, true);
                        BindTexture(commands, shader, kernel.index, EGlobalIlluminationTexture.SurfelIncoming, data.surfelIncomingHandle, true);
                        DispatchList(commands, kernel, data.surfelUploadCount);
                    }
                    if (data.visibilityUploadCount > 0)
                    {
                        ComputeKernel kernel = data.uploadVisibility;
                        commands.SetComputeIntParam(shader, GlobalIlluminationPassUtilityData.UploadCountID, data.visibilityUploadCount);
                        commands.SetComputeBufferParam(shader, kernel.index, GlobalIlluminationPassUtilityData.SRV_UploadQuadsID, data.uploadVisibilityQuadsHandle);
                        BindTexture(commands, shader, kernel.index, EGlobalIlluminationTexture.VisibilityCache, data.visibilityCacheHandle, true);
                        DispatchList(commands, kernel, data.visibilityUploadCount);
                    }
                });
            }

            // 2b. Material capture: the changed owners' surfels drawn with their materials into the surfel state targets.
            if (module.captureDraws.Count > 0)
            {
                RecordCapture(module, capturePointsHandle, surfelsHandle, ref surfelAlbedoHandle, ref surfelEmissiveHandle);
            }

            // 2c. Runtime transport: the traced bricks' sources, depth moments and (synthesized) statics, and the runtime surfels
            // their hits find or allocate, before the visibility refresh and the relight that read those surfels.
            if (module.transportWork.Length > 0)
            {
                RecordTransport(context, module, environment, uniform, transportWorkHandle, transportStaticsHandle, surfelClustersHandle, pagesHandle, bricksHandle, dependenciesHandle,
                    cellRangesHandle, runsHandle, pageTableHandle, ref sourcesHandle, ref surfelsHandle, ref surfelRuntimeHandle, ref probeStaticHandle, ref probeDepthHandle,
                    ref surfelAlbedoHandle, ref surfelEmissiveHandle, ref surfelIncomingHandle, ref visibilityCacheHandle);
            }

            // 3. Ray visibility refresh: the module queues work only for a built ray tracing scene.
            if (module.visibilityWork.Length > 0)
            {
                RGRayTracingPassHandle<GlobalIlluminationVisibilityPassData> passHandle = m_RGBuilder.AddRayTracingPass<GlobalIlluminationVisibilityPassData>(PipelineProfiles.Get(CustomSamplerId.RayTracingGlobalIlluminationVisibility));
                ref GlobalIlluminationVisibilityPassData passData = ref passHandle.GetPassData();
                passData.shader = environment.GlobalIlluminationVisibilityShader;
                passData.accel = environment.Accel;
                passData.width = module.maxVisibilitySurfels;
                passData.height = module.visibilityWork.Length / 2;
                passData.traceScratch = environment.PrepareGlobalIlluminationTraceScratch((uint)passData.width, (uint)passData.height);
                passData.frameIndex = module.solveIndex;
                passData.uniformHandle = passHandle.WriteConstants(uniform);
                passData.pagesHandle = passHandle.ReadBuffer(pagesHandle);
                passData.surfelsHandle = passHandle.ReadBuffer(surfelsHandle);
                passData.lightsHandle = passHandle.ReadBuffer(lightsHandle);
                passData.workHandle = passHandle.ReadBuffer(visibilityWorkHandle);
                passData.instancesHandle = passHandle.ReadBuffer(m_RGBuilder.scoper.QueryBuffer(RayTracingSceneShaderIDs.SRV_RayTracingInstances));
                passData.visibilityCacheHandle = visibilityCacheHandle = passHandle.WriteTexture(visibilityCacheHandle);
                passHandle.EnablePassCulling(false);
                passHandle.SetExecuteFunc((in GlobalIlluminationVisibilityPassData data, in RGRaytracingEncoder commands) =>
                {
                    commands.SetUnifiedAccelerationStructure(data.shader, string.Empty, data.accel);
                    commands.SetUnifiedConstantBuffer(data.shader, GlobalIlluminationPassUtilityData.GlobalIlluminationUniformID, data.uniformHandle);
                    commands.SetUnifiedInt(data.shader, GlobalIlluminationPassUtilityData.FrameIndexID, data.frameIndex);
                    commands.SetUnifiedBuffer(data.shader, GlobalIlluminationPassUtilityData.SRV_PagesID, data.pagesHandle);
                    commands.SetUnifiedBuffer(data.shader, GlobalIlluminationPassUtilityData.SRV_SurfelsID, data.surfelsHandle);
                    commands.SetUnifiedBuffer(data.shader, GlobalIlluminationPassUtilityData.SRV_LightsID, data.lightsHandle);
                    commands.SetUnifiedBuffer(data.shader, GlobalIlluminationPassUtilityData.SRV_VisibilityWorkID, data.workHandle);
                    commands.SetUnifiedBuffer(data.shader, RayTracingSceneShaderIDs.SRV_RayTracingInstances, data.instancesHandle);
                    commands.SetUnifiedTexture(data.shader, GlobalIlluminationPassUtilityData.UAV_TextureIDs[(int)EGlobalIlluminationTexture.VisibilityCache], data.visibilityCacheHandle);
                    commands.DispatchUnified(data.shader, data.traceScratch, (uint)data.width, (uint)data.height, 1u);
                });
            }

            // 3b. ShadowMap visibility refresh: the shadow light's views, then the resolve of its segments.
            if (module.shadowWork.Length > 0)
            {
                visibilityCacheHandle = RecordShadowVisibility(context, module, shadowWorkHandle, shadowViewsHandle, pagesHandle, surfelsHandle, lightsHandle,
                    visibilityCacheHandle, kernels);
            }

            // 4. Relight: the budgeted 64-surfel chunks from the world lights, the probes and the sky transfer.
            if (module.relightChunks.Length > 0)
            {
                RGComputePassHandle<GlobalIlluminationComputePassData> passHandle = m_RGBuilder.AddComputePass<GlobalIlluminationComputePassData>(PipelineProfiles.Get(CustomSamplerId.ComputeGlobalIlluminationSurfelRelighting));
                ref GlobalIlluminationComputePassData passData = ref passHandle.GetPassData();
                passData.kernel = kernels.globalIlluminationSurfelRelight;
                passData.skyScale = skyScale;
                passData.skyRotation = skyRotation;
                passData.count = module.relightChunks.Length;
                passData.uniformHandle = passHandle.WriteConstants(uniform);
                passData.workListHandle = passHandle.ReadBuffer(workChunksHandle);
                passData.pagesHandle = passHandle.ReadBuffer(pagesHandle);
                passData.surfelsHandle = passHandle.ReadBuffer(surfelsHandle);
                passData.runsHandle = passHandle.ReadBuffer(runsHandle);
                passData.lightsHandle = passHandle.ReadBuffer(lightsHandle);
                passData.skyHandle = passHandle.ReadBuffer(skyHandle);
                passData.probeRedHandle = passHandle.ReadTexture(probeRedHandle);
                passData.probeGreenHandle = passHandle.ReadTexture(probeGreenHandle);
                passData.probeBlueHandle = passHandle.ReadTexture(probeBlueHandle);
                passData.visibilityCacheHandle = passHandle.ReadTexture(visibilityCacheHandle);
                passData.surfelIncomingHandle = surfelIncomingHandle = passHandle.WriteTexture(surfelIncomingHandle);
                passHandle.EnablePassCulling(false);
                passHandle.SetExecuteFunc((in GlobalIlluminationComputePassData data, in RGComputeEncoder commands) =>
                {
                    ComputeKernel kernel = data.kernel;
                    ComputeShader shader = kernel.shader;
                    commands.SetComputeConstantBufferParam(shader, GlobalIlluminationPassUtilityData.GlobalIlluminationUniformID, data.uniformHandle);
                    commands.SetComputeBufferParam(shader, kernel.index, GlobalIlluminationPassUtilityData.SRV_WorkListID, data.workListHandle);
                    commands.SetComputeBufferParam(shader, kernel.index, GlobalIlluminationPassUtilityData.SRV_PagesID, data.pagesHandle);
                    commands.SetComputeBufferParam(shader, kernel.index, GlobalIlluminationPassUtilityData.SRV_SurfelsID, data.surfelsHandle);
                    commands.SetComputeBufferParam(shader, kernel.index, GlobalIlluminationPassUtilityData.SRV_RunsID, data.runsHandle);
                    commands.SetComputeBufferParam(shader, kernel.index, GlobalIlluminationPassUtilityData.SRV_LightsID, data.lightsHandle);
                    commands.SetComputeBufferParam(shader, kernel.index, GlobalIlluminationPassUtilityData.SRV_SkySHID, data.skyHandle);
                    commands.SetComputeVectorParam(shader, GlobalIlluminationPassUtilityData.SkyScaleID, data.skyScale);
                    commands.SetComputeVectorParam(shader, GlobalIlluminationPassUtilityData.SkyRotationID, data.skyRotation);
                    BindTexture(commands, shader, kernel.index, EGlobalIlluminationTexture.ProbeRadianceRed, data.probeRedHandle, false);
                    BindTexture(commands, shader, kernel.index, EGlobalIlluminationTexture.ProbeRadianceGreen, data.probeGreenHandle, false);
                    BindTexture(commands, shader, kernel.index, EGlobalIlluminationTexture.ProbeRadianceBlue, data.probeBlueHandle, false);
                    BindTexture(commands, shader, kernel.index, EGlobalIlluminationTexture.VisibilityCache, data.visibilityCacheHandle, false);
                    BindTexture(commands, shader, kernel.index, EGlobalIlluminationTexture.SurfelIncoming, data.surfelIncomingHandle, true);
                    commands.SetComputeIntParam(shader, GlobalIlluminationPassUtilityData.UploadCountID, data.count);
                    DispatchGroups(commands, kernel, data.count);
                });
            }

            // 4b. The mean outgoing radiance of every cluster of the pages just relit.
            if (module.clusterChunks.Length > 0)
            {
                surfelClustersHandle = RecordClusters(module.clusterChunks.Length, workClustersHandle, pagesHandle, surfelsHandle, surfelClustersHandle, surfelIncomingHandle,
                    surfelAlbedoHandle, surfelEmissiveHandle, kernels);
            }

            // 5. Gather: the budgeted bricks of the shading pages.
            if (module.gatherBricks.Length > 0)
            {
                RGComputePassHandle<GlobalIlluminationComputePassData> passHandle = m_RGBuilder.AddComputePass<GlobalIlluminationComputePassData>(PipelineProfiles.Get(CustomSamplerId.ComputeGlobalIlluminationProbeGather));
                ref GlobalIlluminationComputePassData passData = ref passHandle.GetPassData();
                passData.kernel = kernels.globalIlluminationProbeGather;
                passData.skyScale = skyScale;
                passData.skyRotation = skyRotation;
                passData.dispatchX = module.gatherBricks.Length;
                passData.uniformHandle = passHandle.WriteConstants(uniform);
                passData.workListHandle = passHandle.ReadBuffer(workBricksHandle);
                passData.pagesHandle = passHandle.ReadBuffer(pagesHandle);
                passData.bricksHandle = passHandle.ReadBuffer(bricksHandle);
                passData.sourcesHandle = passHandle.ReadBuffer(sourcesHandle);
                passData.dependenciesHandle = passHandle.ReadBuffer(dependenciesHandle);
                passData.surfelClustersHandle = passHandle.ReadBuffer(surfelClustersHandle);
                passData.skyHandle = passHandle.ReadBuffer(skyHandle);
                passData.surfelIncomingHandle = passHandle.ReadTexture(surfelIncomingHandle);
                passData.surfelAlbedoHandle = passHandle.ReadTexture(surfelAlbedoHandle);
                passData.surfelEmissiveHandle = passHandle.ReadTexture(surfelEmissiveHandle);
                // A gather marks the runtime surfels it reads (the sweep frees the ones no gather read for long).
                passData.surfelRuntimeHandle = surfelRuntimeHandle = passHandle.WriteBuffer(surfelRuntimeHandle);
                passData.probeRedHandle = probeRedHandle = passHandle.WriteTexture(probeRedHandle);
                passData.probeGreenHandle = probeGreenHandle = passHandle.WriteTexture(probeGreenHandle);
                passData.probeBlueHandle = probeBlueHandle = passHandle.WriteTexture(probeBlueHandle);
                passHandle.EnablePassCulling(false);
                passHandle.SetExecuteFunc((in GlobalIlluminationComputePassData data, in RGComputeEncoder commands) =>
                {
                    ComputeKernel kernel = data.kernel;
                    ComputeShader shader = kernel.shader;
                    commands.SetComputeConstantBufferParam(shader, GlobalIlluminationPassUtilityData.GlobalIlluminationUniformID, data.uniformHandle);
                    commands.SetComputeBufferParam(shader, kernel.index, GlobalIlluminationPassUtilityData.SRV_WorkListID, data.workListHandle);
                    commands.SetComputeBufferParam(shader, kernel.index, GlobalIlluminationPassUtilityData.SRV_PagesID, data.pagesHandle);
                    commands.SetComputeBufferParam(shader, kernel.index, GlobalIlluminationPassUtilityData.SRV_BricksID, data.bricksHandle);
                    commands.SetComputeBufferParam(shader, kernel.index, GlobalIlluminationPassUtilityData.SRV_SourcesID, data.sourcesHandle);
                    commands.SetComputeBufferParam(shader, kernel.index, GlobalIlluminationPassUtilityData.SRV_DependenciesID, data.dependenciesHandle);
                    commands.SetComputeBufferParam(shader, kernel.index, GlobalIlluminationPassUtilityData.SRV_SurfelClustersID, data.surfelClustersHandle);
                    commands.SetComputeBufferParam(shader, kernel.index, GlobalIlluminationPassUtilityData.SRV_SkySHID, data.skyHandle);
                    commands.SetComputeVectorParam(shader, GlobalIlluminationPassUtilityData.SkyScaleID, data.skyScale);
                    commands.SetComputeVectorParam(shader, GlobalIlluminationPassUtilityData.SkyRotationID, data.skyRotation);
                    BindTexture(commands, shader, kernel.index, EGlobalIlluminationTexture.SurfelIncoming, data.surfelIncomingHandle, false);
                    BindTexture(commands, shader, kernel.index, EGlobalIlluminationTexture.SurfelAlbedo, data.surfelAlbedoHandle, false);
                    BindTexture(commands, shader, kernel.index, EGlobalIlluminationTexture.SurfelEmissive, data.surfelEmissiveHandle, false);
                    commands.SetComputeBufferParam(shader, kernel.index, GlobalIlluminationPassUtilityData.UAV_SurfelRuntimeID, data.surfelRuntimeHandle);
                    BindTexture(commands, shader, kernel.index, EGlobalIlluminationTexture.ProbeRadianceRed, data.probeRedHandle, true);
                    BindTexture(commands, shader, kernel.index, EGlobalIlluminationTexture.ProbeRadianceGreen, data.probeGreenHandle, true);
                    BindTexture(commands, shader, kernel.index, EGlobalIlluminationTexture.ProbeRadianceBlue, data.probeBlueHandle, true);
                    commands.DispatchCompute(shader, kernel.index, data.dispatchX, 1, 1);
                });
            }

            // 6. Seams: resolve into a transient buffer, then apply.
            if (module.seamIndices.Length > 0)
            {
                RecordSeams(module.seamIndices.Length, uniform, workSeamsHandle, seamsHandle, seamValuesHandle, pagesHandle, bricksHandle, pageTableHandle,
                    ref probeRedHandle, ref probeGreenHandle, ref probeBlueHandle, kernels);
            }

            // 7. Runtime surfel sweep: slots of the swept pages that no trace or gather used for long are freed.
            if (module.sweepWork.Length > 0)
            {
                RecordSweep(module, sweepWorkHandle, pagesHandle, surfelsHandle, surfelRuntimeHandle, kernels);
            }

            // 8. Reflection captures: the budgeted faces of the held slots' cubes, from the relit surfels and the sky. The cameras
            // of later frames filter a cube into the reflection atlas once its pass committed (ReflectionContext).
            if (module.reflectionWork.Length > 0)
            {
                RecordReflections(module, skyScale, skyRotation, reflectionWorkHandle, reflectionBindingsHandle, pagesHandle, dependenciesHandle, skyHandle,
                    surfelIncomingHandle, surfelAlbedoHandle, surfelEmissiveHandle, kernels);
            }
        }

        private struct GlobalIlluminationTransportPassData
        {
            public IRayTracingShader shader;
            public IRayTracingAccelStruct accel;
            public GraphicsBuffer traceScratch;
            public RGConstantsHandle uniformHandle;
            public int count, frameIndex;
            public Vector4 parameters;
            public RGBufferHandle workHandle, staticsHandle, surfelClustersHandle, pagesHandle, bricksHandle, dependenciesHandle, cellRangesHandle, runsHandle;
            public RGBufferHandle instancesHandle, positionsHandle, indicesHandle, transformsHandle;
            public RGBufferHandle sourcesHandle, surfelsHandle, surfelRuntimeHandle;
            public RGTextureHandle pageTableHandle, probeStaticHandle, probeDepthHandle, surfelAlbedoHandle, surfelEmissiveHandle, surfelIncomingHandle, visibilityCacheHandle;
        }

        private void RecordTransport(in FrameScopeContext context, GlobalIlluminationModule module, InfinityRayTracingEnvironment environment, in GlobalIlluminationUniform uniform,
            RGBufferHandle workHandle, RGBufferHandle staticsHandle, RGBufferHandle surfelClustersHandle, RGBufferHandle pagesHandle, RGBufferHandle bricksHandle, RGBufferHandle dependenciesHandle,
            RGBufferHandle cellRangesHandle, RGBufferHandle runsHandle, RGTextureHandle pageTableHandle, ref RGBufferHandle sourcesHandle, ref RGBufferHandle surfelsHandle,
            ref RGBufferHandle surfelRuntimeHandle, ref RGTextureHandle probeStaticHandle, ref RGTextureHandle probeDepthHandle, ref RGTextureHandle surfelAlbedoHandle,
            ref RGTextureHandle surfelEmissiveHandle, ref RGTextureHandle surfelIncomingHandle, ref RGTextureHandle visibilityCacheHandle)
        {
            RGRayTracingPassHandle<GlobalIlluminationTransportPassData> passHandle = m_RGBuilder.AddRayTracingPass<GlobalIlluminationTransportPassData>(PipelineProfiles.Get(CustomSamplerId.RayTracingGlobalIlluminationTransport));
            ref GlobalIlluminationTransportPassData passData = ref passHandle.GetPassData();
            passData.shader = environment.GlobalIlluminationTransportShader;
            passData.accel = environment.Accel;
            passData.count = module.transportWork.Length;
            passData.traceScratch = environment.PrepareGlobalIlluminationTransportScratch((uint)BrickLayout.ProbesPerBrick, (uint)passData.count);
            passData.frameIndex = module.solveIndex;
            passData.parameters = new Vector4(module.profile.surfelSpacing, GlobalIlluminationPassUtilityData.RuntimeSurfelSkyRays,
                GatherSamples.ClusterDistance(module.profile.surfelSpacing, module.profile.sourcesPerProbe), 0.0f);
            passData.uniformHandle = passHandle.WriteConstants(uniform);
            passData.workHandle = passHandle.ReadBuffer(workHandle);
            passData.staticsHandle = passHandle.ReadBuffer(staticsHandle);
            passData.surfelClustersHandle = passHandle.ReadBuffer(surfelClustersHandle);
            passData.pagesHandle = passHandle.ReadBuffer(pagesHandle);
            passData.bricksHandle = passHandle.ReadBuffer(bricksHandle);
            passData.dependenciesHandle = passHandle.ReadBuffer(dependenciesHandle);
            passData.cellRangesHandle = passHandle.ReadBuffer(cellRangesHandle);
            passData.runsHandle = passHandle.ReadBuffer(runsHandle);
            passData.instancesHandle = passHandle.ReadBuffer(m_RGBuilder.scoper.QueryBuffer(RayTracingSceneShaderIDs.SRV_RayTracingInstances));
            passData.positionsHandle = passHandle.ReadBuffer(m_RGBuilder.scoper.QueryBuffer(RayTracingSceneShaderIDs.SRV_RayTracingPositions));
            passData.indicesHandle = passHandle.ReadBuffer(m_RGBuilder.scoper.QueryBuffer(RayTracingSceneShaderIDs.SRV_RayTracingIndices));
            passData.transformsHandle = passHandle.ReadBuffer(m_RGBuilder.scoper.QueryBuffer(RayTracingSceneShaderIDs.SRV_RayTracingInstanceTransforms));
            passData.pageTableHandle = passHandle.ReadTexture(pageTableHandle);
            passData.sourcesHandle = sourcesHandle = passHandle.WriteBuffer(sourcesHandle);
            passData.surfelsHandle = surfelsHandle = passHandle.WriteBuffer(surfelsHandle);
            passData.surfelRuntimeHandle = surfelRuntimeHandle = passHandle.WriteBuffer(surfelRuntimeHandle);
            passData.probeStaticHandle = probeStaticHandle = passHandle.WriteTexture(probeStaticHandle);
            passData.probeDepthHandle = probeDepthHandle = passHandle.WriteTexture(probeDepthHandle);
            passData.surfelAlbedoHandle = surfelAlbedoHandle = passHandle.WriteTexture(surfelAlbedoHandle);
            passData.surfelEmissiveHandle = surfelEmissiveHandle = passHandle.WriteTexture(surfelEmissiveHandle);
            passData.surfelIncomingHandle = surfelIncomingHandle = passHandle.WriteTexture(surfelIncomingHandle);
            passData.visibilityCacheHandle = visibilityCacheHandle = passHandle.WriteTexture(visibilityCacheHandle);
            passHandle.EnablePassCulling(false);
            passHandle.SetExecuteFunc((in GlobalIlluminationTransportPassData data, in RGRaytracingEncoder commands) =>
            {
                IRayTracingShader shader = data.shader;
                commands.SetUnifiedAccelerationStructure(shader, string.Empty, data.accel);
                commands.SetUnifiedConstantBuffer(shader, GlobalIlluminationPassUtilityData.GlobalIlluminationUniformID, data.uniformHandle);
                commands.SetUnifiedInt(shader, GlobalIlluminationPassUtilityData.FrameIndexID, data.frameIndex);
                commands.SetUnifiedVector(shader, GlobalIlluminationPassUtilityData.TransportParamsID, data.parameters);
                commands.SetUnifiedBuffer(shader, GlobalIlluminationPassUtilityData.SRV_TransportWorkID, data.workHandle);
                commands.SetUnifiedBuffer(shader, GlobalIlluminationPassUtilityData.SRV_TransportStaticsID, data.staticsHandle);
                commands.SetUnifiedBuffer(shader, GlobalIlluminationPassUtilityData.SRV_SurfelClustersID, data.surfelClustersHandle);
                commands.SetUnifiedBuffer(shader, GlobalIlluminationPassUtilityData.SRV_PagesID, data.pagesHandle);
                commands.SetUnifiedBuffer(shader, GlobalIlluminationPassUtilityData.SRV_BricksID, data.bricksHandle);
                commands.SetUnifiedBuffer(shader, GlobalIlluminationPassUtilityData.SRV_DependenciesID, data.dependenciesHandle);
                commands.SetUnifiedBuffer(shader, GlobalIlluminationPassUtilityData.SRV_CellRangesID, data.cellRangesHandle);
                commands.SetUnifiedBuffer(shader, GlobalIlluminationPassUtilityData.SRV_RunsID, data.runsHandle);
                commands.SetUnifiedBuffer(shader, RayTracingSceneShaderIDs.SRV_RayTracingInstances, data.instancesHandle);
                commands.SetUnifiedBuffer(shader, RayTracingSceneShaderIDs.SRV_RayTracingPositions, data.positionsHandle);
                commands.SetUnifiedBuffer(shader, RayTracingSceneShaderIDs.SRV_RayTracingIndices, data.indicesHandle);
                commands.SetUnifiedBuffer(shader, RayTracingSceneShaderIDs.SRV_RayTracingInstanceTransforms, data.transformsHandle);
                commands.SetUnifiedBuffer(shader, GlobalIlluminationPassUtilityData.UAV_SourcesID, data.sourcesHandle);
                commands.SetUnifiedBuffer(shader, GlobalIlluminationPassUtilityData.UAV_SurfelsID, data.surfelsHandle);
                commands.SetUnifiedBuffer(shader, GlobalIlluminationPassUtilityData.UAV_SurfelRuntimeID, data.surfelRuntimeHandle);
                commands.SetUnifiedTexture(shader, GlobalIlluminationPassUtilityData.SRV_TextureIDs[(int)EGlobalIlluminationTexture.PageTable], data.pageTableHandle);
                commands.SetUnifiedTexture(shader, GlobalIlluminationPassUtilityData.UAV_TextureIDs[(int)EGlobalIlluminationTexture.ProbeStatic], data.probeStaticHandle);
                commands.SetUnifiedTexture(shader, GlobalIlluminationPassUtilityData.UAV_TextureIDs[(int)EGlobalIlluminationTexture.ProbeDepth], data.probeDepthHandle);
                commands.SetUnifiedTexture(shader, GlobalIlluminationPassUtilityData.UAV_TextureIDs[(int)EGlobalIlluminationTexture.SurfelAlbedo], data.surfelAlbedoHandle);
                commands.SetUnifiedTexture(shader, GlobalIlluminationPassUtilityData.UAV_TextureIDs[(int)EGlobalIlluminationTexture.SurfelEmissive], data.surfelEmissiveHandle);
                commands.SetUnifiedTexture(shader, GlobalIlluminationPassUtilityData.UAV_TextureIDs[(int)EGlobalIlluminationTexture.SurfelIncoming], data.surfelIncomingHandle);
                commands.SetUnifiedTexture(shader, GlobalIlluminationPassUtilityData.UAV_TextureIDs[(int)EGlobalIlluminationTexture.VisibilityCache], data.visibilityCacheHandle);
                commands.DispatchUnified(shader, data.traceScratch, (uint)BrickLayout.ProbesPerBrick, (uint)data.count, 1u);
            });
        }

        private RGBufferHandle RecordClusters(int chunkCount, RGBufferHandle workClustersHandle, RGBufferHandle pagesHandle, RGBufferHandle surfelsHandle,
            RGBufferHandle surfelClustersHandle, RGTextureHandle surfelIncomingHandle, RGTextureHandle surfelAlbedoHandle, RGTextureHandle surfelEmissiveHandle, PipelineKernels kernels)
        {
            RGComputePassHandle<GlobalIlluminationComputePassData> passHandle = m_RGBuilder.AddComputePass<GlobalIlluminationComputePassData>(PipelineProfiles.Get(CustomSamplerId.ComputeGlobalIlluminationClusterAverage));
            ref GlobalIlluminationComputePassData passData = ref passHandle.GetPassData();
            passData.kernel = kernels.globalIlluminationAverageClusters;
            passData.count = chunkCount;
            passData.workListHandle = passHandle.ReadBuffer(workClustersHandle);
            passData.pagesHandle = passHandle.ReadBuffer(pagesHandle);
            passData.surfelsHandle = passHandle.ReadBuffer(surfelsHandle);
            passData.surfelIncomingHandle = passHandle.ReadTexture(surfelIncomingHandle);
            passData.surfelAlbedoHandle = passHandle.ReadTexture(surfelAlbedoHandle);
            passData.surfelEmissiveHandle = passHandle.ReadTexture(surfelEmissiveHandle);
            passData.surfelClustersHandle = surfelClustersHandle = passHandle.WriteBuffer(surfelClustersHandle);
            passHandle.EnablePassCulling(false);
            passHandle.SetExecuteFunc((in GlobalIlluminationComputePassData data, in RGComputeEncoder commands) =>
            {
                ComputeKernel kernel = data.kernel;
                ComputeShader shader = kernel.shader;
                commands.SetComputeIntParam(shader, GlobalIlluminationPassUtilityData.UploadCountID, data.count);
                commands.SetComputeBufferParam(shader, kernel.index, GlobalIlluminationPassUtilityData.SRV_WorkListID, data.workListHandle);
                commands.SetComputeBufferParam(shader, kernel.index, GlobalIlluminationPassUtilityData.SRV_PagesID, data.pagesHandle);
                commands.SetComputeBufferParam(shader, kernel.index, GlobalIlluminationPassUtilityData.SRV_SurfelsID, data.surfelsHandle);
                commands.SetComputeBufferParam(shader, kernel.index, GlobalIlluminationPassUtilityData.UAV_SurfelClustersID, data.surfelClustersHandle);
                BindTexture(commands, shader, kernel.index, EGlobalIlluminationTexture.SurfelIncoming, data.surfelIncomingHandle, false);
                BindTexture(commands, shader, kernel.index, EGlobalIlluminationTexture.SurfelAlbedo, data.surfelAlbedoHandle, false);
                BindTexture(commands, shader, kernel.index, EGlobalIlluminationTexture.SurfelEmissive, data.surfelEmissiveHandle, false);
                DispatchGroups(commands, kernel, data.count);
            });
            return surfelClustersHandle;
        }

        private struct GlobalIlluminationSweepPassData
        {
            public ComputeKernel kernel;
            public int count, groups;
            public RGBufferHandle workHandle, pagesHandle, surfelsHandle, surfelRuntimeHandle;
        }

        private void RecordSweep(GlobalIlluminationModule module, RGBufferHandle workHandle, RGBufferHandle pagesHandle, RGBufferHandle surfelsHandle,
            RGBufferHandle surfelRuntimeHandle, PipelineKernels kernels)
        {
            RGComputePassHandle<GlobalIlluminationSweepPassData> passHandle = m_RGBuilder.AddComputePass<GlobalIlluminationSweepPassData>(PipelineProfiles.Get(CustomSamplerId.ComputeGlobalIlluminationSurfelSweep));
            ref GlobalIlluminationSweepPassData passData = ref passHandle.GetPassData();
            passData.kernel = kernels.globalIlluminationSweepRuntimeSurfels;
            passData.count = module.sweepWork.Length;
            passData.groups = (module.directory.runtimeSurfels + 63) / 64;
            passData.workHandle = passHandle.ReadBuffer(workHandle);
            passData.pagesHandle = passHandle.ReadBuffer(pagesHandle);
            passData.surfelsHandle = passHandle.WriteBuffer(surfelsHandle);
            passData.surfelRuntimeHandle = passHandle.WriteBuffer(surfelRuntimeHandle);
            passHandle.EnablePassCulling(false);
            passHandle.SetExecuteFunc((in GlobalIlluminationSweepPassData data, in RGComputeEncoder commands) =>
            {
                ComputeKernel kernel = data.kernel;
                ComputeShader shader = kernel.shader;
                commands.SetComputeBufferParam(shader, kernel.index, GlobalIlluminationPassUtilityData.SRV_SweepWorkID, data.workHandle);
                commands.SetComputeBufferParam(shader, kernel.index, GlobalIlluminationPassUtilityData.SRV_PagesID, data.pagesHandle);
                commands.SetComputeBufferParam(shader, kernel.index, GlobalIlluminationPassUtilityData.UAV_SurfelsID, data.surfelsHandle);
                commands.SetComputeBufferParam(shader, kernel.index, GlobalIlluminationPassUtilityData.UAV_SurfelRuntimeID, data.surfelRuntimeHandle);
                commands.DispatchCompute(shader, kernel.index, data.groups, data.count, 1);
            });
        }

        // One dispatch per work entry (a held slot with faces to relight): the entry's cube is its only output.
        private void RecordReflections(GlobalIlluminationModule module, Vector4 skyScale, Vector4 skyRotation, RGBufferHandle workHandle, RGBufferHandle bindingsHandle,
            RGBufferHandle pagesHandle, RGBufferHandle dependenciesHandle, RGBufferHandle skyHandle, RGTextureHandle surfelIncomingHandle,
            RGTextureHandle surfelAlbedoHandle, RGTextureHandle surfelEmissiveHandle, PipelineKernels kernels)
        {
            RGComputePassHandle<GlobalIlluminationReflectionPassData> passHandle = m_RGBuilder.AddComputePass<GlobalIlluminationReflectionPassData>(PipelineProfiles.Get(CustomSamplerId.ComputeGlobalIlluminationReflectionRelighting));
            ref GlobalIlluminationReflectionPassData passData = ref passHandle.GetPassData();
            passData.kernel = kernels.globalIlluminationRelightReflection;
            passData.count = module.reflectionWork.Length;
            passData.groups = (module.profile.reflectionResolution + 7) / 8;
            passData.skyScale = skyScale;
            passData.skyRotation = skyRotation;
            passData.workHandle = passHandle.ReadBuffer(workHandle);
            passData.bindingsHandle = passHandle.ReadBuffer(bindingsHandle);
            passData.pagesHandle = passHandle.ReadBuffer(pagesHandle);
            passData.dependenciesHandle = passHandle.ReadBuffer(dependenciesHandle);
            passData.skyHandle = passHandle.ReadBuffer(skyHandle);
            passData.surfelIncomingHandle = passHandle.ReadTexture(surfelIncomingHandle);
            passData.surfelAlbedoHandle = passHandle.ReadTexture(surfelAlbedoHandle);
            passData.surfelEmissiveHandle = passHandle.ReadTexture(surfelEmissiveHandle);
            for (int entry = 0; entry < passData.count; ++entry)
            {
                m_ReflectionTargetsHandle[entry] = passHandle.WriteTexture(m_RGBuilder.ImportTexture(module.ReadReflectionTarget(entry)));
            }
            passData.targetsHandle = m_ReflectionTargetsHandle;
            passHandle.EnablePassCulling(false);
            passHandle.SetExecuteFunc((in GlobalIlluminationReflectionPassData data, in RGComputeEncoder commands) =>
            {
                ComputeKernel kernel = data.kernel;
                ComputeShader shader = kernel.shader;
                commands.SetComputeBufferParam(shader, kernel.index, GlobalIlluminationPassUtilityData.SRV_ReflectionWorkID, data.workHandle);
                commands.SetComputeBufferParam(shader, kernel.index, GlobalIlluminationPassUtilityData.SRV_ReflectionBindingsID, data.bindingsHandle);
                commands.SetComputeBufferParam(shader, kernel.index, GlobalIlluminationPassUtilityData.SRV_PagesID, data.pagesHandle);
                commands.SetComputeBufferParam(shader, kernel.index, GlobalIlluminationPassUtilityData.SRV_DependenciesID, data.dependenciesHandle);
                commands.SetComputeBufferParam(shader, kernel.index, GlobalIlluminationPassUtilityData.SRV_SkySHID, data.skyHandle);
                commands.SetComputeVectorParam(shader, GlobalIlluminationPassUtilityData.SkyScaleID, data.skyScale);
                commands.SetComputeVectorParam(shader, GlobalIlluminationPassUtilityData.SkyRotationID, data.skyRotation);
                BindTexture(commands, shader, kernel.index, EGlobalIlluminationTexture.SurfelIncoming, data.surfelIncomingHandle, false);
                BindTexture(commands, shader, kernel.index, EGlobalIlluminationTexture.SurfelAlbedo, data.surfelAlbedoHandle, false);
                BindTexture(commands, shader, kernel.index, EGlobalIlluminationTexture.SurfelEmissive, data.surfelEmissiveHandle, false);
                for (int entry = 0; entry < data.count; ++entry)
                {
                    commands.SetComputeIntParam(shader, GlobalIlluminationPassUtilityData.ReflectionEntryID, entry);
                    commands.SetComputeTextureParam(shader, kernel.index, GlobalIlluminationPassUtilityData.UAV_ReflectionID, data.targetsHandle[entry]);
                    commands.DispatchCompute(shader, kernel.index, data.groups, data.groups, 6);
                }
            });
        }

        // The lists come before the raster pass: creating one records the pass that brings the mesh transforms up to date.
        internal static RGRasterPassHandle<GlobalIlluminationShadowPassData> AddShadowRasterPass(RGBuilder graph, ReadOnlySpan<RGMeshViewHandle> views, MeshPassId occluderPass)
        {
            var draws = graph.GetRecordingArray<RGMeshDrawListHandle>(views.Length);
            for (int view = 0; view < views.Length; ++view)
            {
                draws[view] = graph.CreateMeshDrawList(views[view], occluderPass);
            }

            var passHandle = graph.AddRasterPass<GlobalIlluminationShadowPassData>(PipelineProfiles.Get(CustomSamplerId.RasterGlobalIlluminationShadow));
            passHandle.GetPassData().meshDrawListsHandle = draws;
            for (int view = 0; view < views.Length; ++view)
            {
                draws[view] = passHandle.UseMeshDrawList(draws[view]);
            }
            return passHandle;
        }

        // The shadow light's views drawn into one transient depth atlas (one tile per view): the occluder mesh pass of the
        // mesh world and the native renderers that occlude, through their ShadowCaster pass, both with the shadow passes'
        // caster projection. The resolve then reads the atlas into the visibility cache, its last reader.
        private RGTextureHandle RecordShadowVisibility(in FrameScopeContext context, GlobalIlluminationModule module, RGBufferHandle workHandle, RGBufferHandle viewsHandle,
            RGBufferHandle pagesHandle, RGBufferHandle surfelsHandle, RGBufferHandle lightsHandle, RGTextureHandle visibilityCacheHandle, PipelineKernels kernels)
        {
            LightModule lights = context.sceneWorld.lights;
            int lightIndex = module.shadowLight;
            int viewCount = module.shadowViews.Length;
            int resolution = module.shadowResolution;
            int cullingMask = lights.worldCullingMasks[lightIndex];
            uint casterLayers = (uint)lights.worldLights[lightIndex].shadowLayer;

            var atlasDescriptor = new TextureDescriptor(resolution * viewCount, resolution)
            {
                name = GlobalIlluminationPassUtilityData.ShadowAtlasName,
                dimension = TextureDimension.Tex2D,
                colorFormat = GraphicsFormat.None,
                depthStencilFormat = GraphicsFormat.D32_SFloat,
                filterMode = FilterMode.Point,
            };
            RGTextureHandle atlasHandle = m_RGBuilder.CreateTexture(atlasDescriptor);

            for (int view = 0; view < viewCount; ++view)
            {
                GeometryUtility.CalculateFrustumPlanes(module.ShadowCullingMatrix(view), m_ShadowPlanes);
                m_ShadowViewDescs[view] = new MeshViewDesc(MeshCullingContext.Create(m_ShadowPlanes, cullingMask, ulong.MaxValue, casterLayers, true, s_ShadowLod), default, context.meshBackendPolicy);
            }
            m_RGBuilder.CullMeshViews(new ReadOnlySpan<MeshViewDesc>(m_ShadowViewDescs, 0, viewCount), new Span<RGMeshViewHandle>(m_ShadowViewsHandle, 0, viewCount));

            RGRasterPassHandle<GlobalIlluminationShadowPassData> passHandle = AddShadowRasterPass(m_RGBuilder, new ReadOnlySpan<RGMeshViewHandle>(m_ShadowViewsHandle, 0, viewCount), m_OccluderPass);
            passHandle.EnablePassCulling(false);
            passHandle.SetDepthStencilAttachment(atlasHandle, RenderBufferLoadAction.Clear, RenderBufferStoreAction.Store, EDepthAccess.Write);
            ref GlobalIlluminationShadowPassData passData = ref passHandle.GetPassData();
            passData.viewCount = viewCount;
            passData.resolution = resolution;
            passData.shadowMatrices = m_RGBuilder.GetRecordingArray<Matrix4x4>(viewCount);
            passData.casterLights = m_RGBuilder.GetRecordingArray<Vector4>(viewCount);
            passData.nativeFirst = m_RGBuilder.GetRecordingArray<int>(viewCount);
            passData.nativeCount = m_RGBuilder.GetRecordingArray<int>(viewCount);
            NativeRendererTable natives = context.sceneWorld.natives;
            m_NativeDraws.Clear();
            for (int view = 0; view < viewCount; ++view)
            {
                passData.shadowMatrices[view] = module.shadowViews[view].worldToShadow;
                passData.casterLights[view] = module.ShadowCasterLight(view);
                passData.nativeFirst[view] = m_NativeDraws.Count;
                GeometryUtility.CalculateFrustumPlanes(module.ShadowCullingMatrix(view), m_ShadowPlanes);
                for (int slot = 0; slot < natives.slotCount; ++slot)
                {
                    NativeRenderer entry = natives[slot];
                    if (!entry.live || !entry.active || !entry.castsShadow || (cullingMask & (1 << entry.layer)) == 0 || (entry.renderingLayers & casterLayers) == 0
                        || !GeometryUtility.TestPlanesAABB(m_ShadowPlanes, entry.bounds))
                    {
                        continue;
                    }
                    entry.renderer.GetSharedMaterials(m_SharedMaterials);
                    for (int submesh = 0; submesh < entry.mesh.subMeshCount && submesh < m_SharedMaterials.Count; ++submesh)
                    {
                        Material material = m_SharedMaterials[submesh];
                        int pass = material != null ? MaterialRouteUtility.ReadShadowCasterPass(material) : -1;
                        if (pass >= 0)
                        {
                            m_NativeDraws.Add((entry.renderer, material, submesh, pass));
                        }
                    }
                }
                passData.nativeCount[view] = m_NativeDraws.Count - passData.nativeFirst[view];
            }
            int drawCount = m_NativeDraws.Count;
            passData.nativeRenderers = m_RGBuilder.GetRecordingArray<Renderer>(drawCount);
            passData.nativeMaterials = m_RGBuilder.GetRecordingArray<Material>(drawCount);
            passData.nativeSubmeshes = m_RGBuilder.GetRecordingArray<int>(drawCount);
            passData.nativePasses = m_RGBuilder.GetRecordingArray<int>(drawCount);
            for (int i = 0; i < drawCount; ++i)
            {
                (passData.nativeRenderers[i], passData.nativeMaterials[i], passData.nativeSubmeshes[i], passData.nativePasses[i]) = m_NativeDraws[i];
            }
            passHandle.SetExecuteFunc((in GlobalIlluminationShadowPassData data, in RGRasterEncoder commands) =>
            {
                for (int view = 0; view < data.viewCount; ++view)
                {
                    commands.SetViewport(new Rect(view * data.resolution, 0, data.resolution, data.resolution));
                    commands.SetGlobalDepthBias(0.0f, 0.0f);
                    commands.SetGlobalVector(PassShaderIDs.ShadowCasterBias, Vector4.zero);
                    commands.SetGlobalVector(PassShaderIDs.ShadowCasterLight, data.casterLights[view]);
                    commands.SetGlobalMatrix(PassShaderIDs.ShadowCasterViewProj, data.shadowMatrices[view]);
                    commands.SubmitMeshDrawList(data.meshDrawListsHandle[view]);
                    for (int i = data.nativeFirst[view]; i < data.nativeFirst[view] + data.nativeCount[view]; ++i)
                    {
                        commands.DrawRenderer(data.nativeRenderers[i], data.nativeMaterials[i], data.nativeSubmeshes[i], data.nativePasses[i]);
                    }
                }
            });

            RGComputePassHandle<GlobalIlluminationShadowResolvePassData> resolveHandle = m_RGBuilder.AddComputePass<GlobalIlluminationShadowResolvePassData>(PipelineProfiles.Get(CustomSamplerId.ComputeGlobalIlluminationShadowResolve));
            ref GlobalIlluminationShadowResolvePassData resolveData = ref resolveHandle.GetPassData();
            resolveData.kernel = kernels.globalIlluminationResolveShadowVisibility;
            resolveData.width = resolveData.kernel.GroupsX(module.maxShadowSegment);
            resolveData.height = module.shadowWork.Length / 2;
            resolveData.workHandle = resolveHandle.ReadBuffer(workHandle);
            resolveData.viewsHandle = resolveHandle.ReadBuffer(viewsHandle);
            resolveData.pagesHandle = resolveHandle.ReadBuffer(pagesHandle);
            resolveData.surfelsHandle = resolveHandle.ReadBuffer(surfelsHandle);
            resolveData.lightsHandle = resolveHandle.ReadBuffer(lightsHandle);
            resolveData.atlasHandle = resolveHandle.ReadTexture(atlasHandle);
            resolveData.visibilityCacheHandle = visibilityCacheHandle = resolveHandle.WriteTexture(visibilityCacheHandle);
            resolveHandle.EnablePassCulling(false);
            resolveHandle.SetExecuteFunc((in GlobalIlluminationShadowResolvePassData data, in RGComputeEncoder commands) =>
            {
                ComputeKernel kernel = data.kernel;
                ComputeShader shader = kernel.shader;
                commands.SetComputeBufferParam(shader, kernel.index, GlobalIlluminationPassUtilityData.SRV_ShadowWorkID, data.workHandle);
                commands.SetComputeBufferParam(shader, kernel.index, GlobalIlluminationPassUtilityData.SRV_ShadowViewsID, data.viewsHandle);
                commands.SetComputeBufferParam(shader, kernel.index, GlobalIlluminationPassUtilityData.SRV_PagesID, data.pagesHandle);
                commands.SetComputeBufferParam(shader, kernel.index, GlobalIlluminationPassUtilityData.SRV_SurfelsID, data.surfelsHandle);
                commands.SetComputeBufferParam(shader, kernel.index, GlobalIlluminationPassUtilityData.SRV_LightsID, data.lightsHandle);
                commands.SetComputeTextureParam(shader, kernel.index, GlobalIlluminationPassUtilityData.SRV_ShadowAtlasID, data.atlasHandle);
                BindTexture(commands, shader, kernel.index, EGlobalIlluminationTexture.VisibilityCache, data.visibilityCacheHandle, true);
                commands.DispatchCompute(shader, kernel.index, data.width, data.height, 1);
            });
            return visibilityCacheHandle;
        }

        // One point per surfel into the albedo and emission state targets, one draw per material (its SurfelCapture pass).
        private void RecordCapture(GlobalIlluminationModule module, RGBufferHandle pointsHandle, RGBufferHandle surfelsHandle,
            ref RGTextureHandle surfelAlbedoHandle, ref RGTextureHandle surfelEmissiveHandle)
        {
            IReadOnlyList<(Material material, int first, int count)> draws = module.captureDraws;
            RGRasterPassHandle<GlobalIlluminationCapturePassData> passHandle = m_RGBuilder.AddRasterPass<GlobalIlluminationCapturePassData>(PipelineProfiles.Get(CustomSamplerId.RasterGlobalIlluminationMaterialCapture));
            passHandle.EnablePassCulling(false);
            surfelAlbedoHandle = passHandle.SetColorAttachment(surfelAlbedoHandle, 0, RenderBufferLoadAction.Load, RenderBufferStoreAction.Store);
            surfelEmissiveHandle = passHandle.SetColorAttachment(surfelEmissiveHandle, 1, RenderBufferLoadAction.Load, RenderBufferStoreAction.Store);
            ref GlobalIlluminationCapturePassData passData = ref passHandle.GetPassData();
            passData.pointsHandle = passHandle.ReadBuffer(pointsHandle);
            passData.surfelsHandle = passHandle.ReadBuffer(surfelsHandle);
            passData.target = new Vector4(GlobalIlluminationProfile.SurfelStateWidth, module.capacity.surfels / GlobalIlluminationProfile.SurfelStateWidth, 0.0f, 0.0f);
            passData.materials = m_RGBuilder.GetRecordingArray<Material>(draws.Count);
            passData.passes = m_RGBuilder.GetRecordingArray<int>(draws.Count);
            passData.counts = m_RGBuilder.GetRecordingArray<int>(draws.Count);
            passData.properties = m_RGBuilder.GetRecordingArray<MaterialPropertyBlock>(draws.Count);
            int drawCount = 0;
            foreach ((Material material, int first, int count) in draws)
            {
                // A shader without the pass keeps its surfels' cooked values.
                int pass = MaterialRouteUtility.ReadSurfelCapturePass(material);
                if (pass < 0)
                {
                    continue;
                }
                if (drawCount == m_CaptureProperties.Count)
                {
                    m_CaptureProperties.Add(new MaterialPropertyBlock());
                }
                MaterialPropertyBlock properties = m_CaptureProperties[drawCount];
                properties.SetInt(GlobalIlluminationPassUtilityData.CaptureFirstID, first);
                passData.materials[drawCount] = material;
                passData.passes[drawCount] = pass;
                passData.counts[drawCount] = count;
                passData.properties[drawCount] = properties;
                ++drawCount;
            }
            passData.drawCount = drawCount;
            passHandle.SetExecuteFunc((in GlobalIlluminationCapturePassData data, in RGRasterEncoder commands) =>
            {
                commands.SetViewport(new Rect(0.0f, 0.0f, data.target.x, data.target.y));
                commands.SetGlobalVector(GlobalIlluminationPassUtilityData.CaptureTargetID, data.target);
                commands.SetGlobalBuffer(GlobalIlluminationPassUtilityData.SRV_CapturePointsID, data.pointsHandle);
                commands.SetGlobalBuffer(GlobalIlluminationPassUtilityData.SRV_SurfelsID, data.surfelsHandle);
                for (int i = 0; i < data.drawCount; ++i)
                {
                    commands.DrawProcedural(Matrix4x4.identity, data.materials[i], data.passes[i], MeshTopology.Points, data.counts[i], 1, data.properties[i]);
                }
            });
        }

        private void RecordSeams(int seamCount, in GlobalIlluminationUniform uniform, RGBufferHandle workSeamsHandle, RGBufferHandle seamsHandle, RGBufferHandle seamValuesHandle,
            RGBufferHandle pagesHandle, RGBufferHandle bricksHandle, RGTextureHandle pageTableHandle,
            ref RGTextureHandle probeRedHandle, ref RGTextureHandle probeGreenHandle, ref RGTextureHandle probeBlueHandle, PipelineKernels kernels)
        {
            for (int step = 0; step < 2; ++step)
            {
                bool resolve = step == 0;
                RGComputePassHandle<GlobalIlluminationComputePassData> passHandle = m_RGBuilder.AddComputePass<GlobalIlluminationComputePassData>(PipelineProfiles.Get(CustomSamplerId.ComputeGlobalIlluminationSeamResolve));
                ref GlobalIlluminationComputePassData passData = ref passHandle.GetPassData();
                passData.kernel = resolve ? kernels.globalIlluminationSeamResolve : kernels.globalIlluminationSeamApply;
                passData.resolve = resolve;
                passData.count = seamCount;
                passData.uniformHandle = passHandle.WriteConstants(uniform);
                passData.workListHandle = passHandle.ReadBuffer(workSeamsHandle);
                passData.seamsHandle = passHandle.ReadBuffer(seamsHandle);
                if (resolve)
                {
                    // The seam's source page is found through the page table, its brick through the page record.
                    passData.pagesHandle = passHandle.ReadBuffer(pagesHandle);
                    passData.bricksHandle = passHandle.ReadBuffer(bricksHandle);
                    passData.pageTableHandle = passHandle.ReadTexture(pageTableHandle);
                    passData.probeRedHandle = passHandle.ReadTexture(probeRedHandle);
                    passData.probeGreenHandle = passHandle.ReadTexture(probeGreenHandle);
                    passData.probeBlueHandle = passHandle.ReadTexture(probeBlueHandle);
                    passData.seamValuesHandle = seamValuesHandle = passHandle.WriteBuffer(seamValuesHandle);
                }
                else
                {
                    passData.seamValuesHandle = seamValuesHandle = passHandle.WriteBuffer(seamValuesHandle);
                    passData.probeRedHandle = probeRedHandle = passHandle.WriteTexture(probeRedHandle);
                    passData.probeGreenHandle = probeGreenHandle = passHandle.WriteTexture(probeGreenHandle);
                    passData.probeBlueHandle = probeBlueHandle = passHandle.WriteTexture(probeBlueHandle);
                }
                passHandle.EnablePassCulling(false);
                passHandle.SetExecuteFunc((in GlobalIlluminationComputePassData data, in RGComputeEncoder commands) =>
                {
                    ComputeKernel kernel = data.kernel;
                    ComputeShader shader = kernel.shader;
                    bool resolving = data.resolve;
                    commands.SetComputeConstantBufferParam(shader, GlobalIlluminationPassUtilityData.GlobalIlluminationUniformID, data.uniformHandle);
                    commands.SetComputeIntParam(shader, GlobalIlluminationPassUtilityData.UploadCountID, data.count);
                    commands.SetComputeBufferParam(shader, kernel.index, GlobalIlluminationPassUtilityData.SRV_WorkListID, data.workListHandle);
                    commands.SetComputeBufferParam(shader, kernel.index, GlobalIlluminationPassUtilityData.SRV_SeamsID, data.seamsHandle);
                    commands.SetComputeBufferParam(shader, kernel.index, GlobalIlluminationPassUtilityData.UAV_SeamValuesID, data.seamValuesHandle);
                    if (resolving)
                    {
                        commands.SetComputeBufferParam(shader, kernel.index, GlobalIlluminationPassUtilityData.SRV_PagesID, data.pagesHandle);
                        commands.SetComputeBufferParam(shader, kernel.index, GlobalIlluminationPassUtilityData.SRV_BricksID, data.bricksHandle);
                        BindTexture(commands, shader, kernel.index, EGlobalIlluminationTexture.PageTable, data.pageTableHandle, false);
                    }
                    BindTexture(commands, shader, kernel.index, EGlobalIlluminationTexture.ProbeRadianceRed, data.probeRedHandle, !resolving);
                    BindTexture(commands, shader, kernel.index, EGlobalIlluminationTexture.ProbeRadianceGreen, data.probeGreenHandle, !resolving);
                    BindTexture(commands, shader, kernel.index, EGlobalIlluminationTexture.ProbeRadianceBlue, data.probeBlueHandle, !resolving);
                    DispatchList(commands, kernel, data.count);
                });
            }
        }

        // A list kernel (64 threads per group) over count elements, in rows of 1024 groups: one axis holds at most 65535
        // groups, and a reseed of a large profile is longer than that. The kernels index by ListIndex (row * 65536 + x).
        private const int ListGroupsPerRow = 1024;

        private static void DispatchList(in RGComputeEncoder commands, in ComputeKernel kernel, int count) => DispatchGroups(commands, kernel, kernel.GroupsX(count));

        // One group per work entry, in rows of 1024 groups: the kernel's entry is GroupListIndex (row * 1024 + x).
        private static void DispatchGroups(in RGComputeEncoder commands, in ComputeKernel kernel, int groups)
        {
            commands.DispatchCompute(kernel.shader, kernel.index, Math.Min(groups, ListGroupsPerRow), (groups + ListGroupsPerRow - 1) / ListGroupsPerRow, 1);
        }

        private static void BindTexture(in RGComputeEncoder commands, ComputeShader shader, int kernel, EGlobalIlluminationTexture texture, RGTextureHandle textureHandle, bool write)
        {
            int id = write ? GlobalIlluminationPassUtilityData.UAV_TextureIDs[(int)texture] : GlobalIlluminationPassUtilityData.SRV_TextureIDs[(int)texture];
            commands.SetComputeTextureParam(shader, kernel, id, textureHandle);
        }

        private static void SetIfAny<T>(in RGTransferEncoder commands, GraphicsBuffer buffer, NativeArray<T> data) where T : struct
        {
            if (data.Length > 0)
            {
                commands.SetBufferData(buffer, data, 0, 0, data.Length);
            }
        }

        private static void SetRanges<T>(in RGTransferEncoder commands, GraphicsBuffer buffer, NativeArray<T> data, NativeArray<GlobalIlluminationUploadRange> ranges) where T : struct
        {
            for (int i = 0; i < ranges.Length; ++i)
            {
                GlobalIlluminationUploadRange range = ranges[i];
                if (range.count > 0)
                {
                    commands.SetBufferData(buffer, data, range.sourceStart, range.destinationStart, range.count);
                }
            }
        }

        private static int UnsafeStride<T>() where T : struct => Unity.Collections.LowLevel.Unsafe.UnsafeUtility.SizeOf<T>();
    }
}
