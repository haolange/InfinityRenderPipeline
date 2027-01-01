using System;
using System.Collections.Generic;
using UnityEngine.Rendering;
using InfinityTech.Rendering.RenderGraph;
using InfinityTech.Rendering.MeshPipeline;

using InfinityTech.Rendering.GlobalIllumination;
using InfinityTech.Rendering.SceneModules;

namespace InfinityTech.Rendering.Pipeline
{
    // The desktop deferred pipeline: every frame feature, deferred shading, async compute where the device has it.
    public class InfinityRenderPipeline : InfinityRenderPipelineBase
    {
        // Every EFrameFeature; each camera produces depth, the G-buffer, deferred shading and the display. Every mesh pass of
        // InfinityMeshPasses, with Shadow as the shadow caster pass.
        internal static readonly PipelineCapabilities s_Capabilities = new PipelineCapabilities(
            (EFrameFeature[])Enum.GetValues(typeof(EFrameFeature)),
            new[] { EFrameFeature.Depth, EFrameFeature.GBuffer, EFrameFeature.DeferredShading, EFrameFeature.Display },
            asyncCompute: true, meshPasses: InfinityMeshPasses.all, shadowCasterPass: InfinityMeshPasses.Shadow);

        // One instance per pass for the pipeline's lifetime, built from the render context's services at construction (R3).
        private readonly LightUploadPass m_LightUploadPass;
        private readonly LightCookiePass m_LightCookiePass;
        private readonly LightTileMaskPass m_LightTileMaskPass;
        private readonly ReflectionProbePass m_ReflectionProbePass;
        private readonly AnalyticShadowPass m_AnalyticShadowPass;
        private readonly CombineLutPass m_CombineLutPass;
        private readonly AtmosphericLUTPass m_AtmosphericLUTPass;
        private readonly ShadingLookupPass m_ShadingLookupPass;
        private readonly TemporalColorSourcePass m_TemporalColorSourcePass;
        private readonly HiZPass m_HiZPass;
        private readonly MeshOcclusionPass m_MeshOcclusionPass;
        private readonly DepthPass m_DepthPass;
        private readonly DBufferPass m_DBufferPass;
        private readonly GBufferPass m_GBufferPass;
        private readonly MotionPass m_MotionPass;
        private readonly HalfResDownsamplePass m_HalfResDownsamplePass;
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
        private readonly RenderCapturePass m_RenderCapturePass;
        private readonly DebugViewPass m_DebugViewPass;
#endif
        private readonly RayTracingScenePass m_RayTracingScenePass;
        private readonly GlobalIlluminationPass m_GlobalIlluminationPass;
        private readonly RTAOPass m_RTAOPass;
        private readonly GTAOPass m_GTAOPass;
        private readonly ContactShadowPass m_ContactShadowPass;
        private readonly SSRPass m_SSRPass;
        private readonly SSGIPass m_SSGIPass;
        private readonly ShadowCasterCulling m_ShadowCasterCulling;
        private readonly CascadeShadowPass m_CascadeShadowPass;
        private readonly LocalShadowPass m_LocalShadowPass;
        private readonly ShadowMomentPass m_ShadowMomentPass;
        private readonly DeferredShadingPass m_DeferredShadingPass;
        private readonly EmissivePass m_EmissivePass;
        private readonly ForwardPass m_ForwardPass;
        private readonly SubsurfacePass m_SubsurfacePass;
        private readonly AtmosphericSkyFogPass m_AtmosphericSkyFogPass;
        private readonly TranslucentPass m_TranslucentPass;
        private readonly VolumetricCloudPass m_VolumetricCloudPass;
        private readonly VolumetricFogPass m_VolumetricFogPass;
        private readonly FogCompositePass m_FogCompositePass;
        private readonly ColorPyramidPass m_ColorPyramidPass;
        private readonly TemporalReconstructionPass m_TemporalReconstructionPass;
        private readonly FinalOutputPass m_FinalOutputPass;
        private readonly PostProcessingPass m_PostProcessingPass;
        private readonly UIOverlayPass m_UIOverlayPass;
        private readonly UtilityPass m_UtilityPass;

        public InfinityRenderPipeline(InfinityRenderPipelineAsset asset) : base(asset, s_Capabilities)
        {
            try
            {
                // Passes in dependency order: a pass another one calls is built first.
                RGBuilder graph = renderContext.graph;
                m_LightUploadPass = new LightUploadPass(graph);
                m_LightCookiePass = new LightCookiePass(graph, resources, renderContext.sceneWorld.lights.cookieAtlas);
                m_LightTileMaskPass = new LightTileMaskPass(graph, resources);
                m_ReflectionProbePass = new ReflectionProbePass(graph, resources, renderContext.sceneWorld.probes.atlas);
                m_AnalyticShadowPass = new AnalyticShadowPass(graph);
                m_CombineLutPass = new CombineLutPass(graph, resources);
                m_AtmosphericLUTPass = new AtmosphericLUTPass(graph, resources, renderContext.atmosphereCache);
                m_ShadingLookupPass = new ShadingLookupPass(graph, resources, settings, renderContext.shadingLookup);
                m_TemporalColorSourcePass = new TemporalColorSourcePass(graph, resources);
                m_HiZPass = new HiZPass(graph, resources);
                m_MeshOcclusionPass = new MeshOcclusionPass(graph, m_HiZPass, InfinityMeshPasses.Depth);
                m_DepthPass = new DepthPass(graph, settings, InfinityMeshPasses.Depth);
                m_DBufferPass = new DBufferPass(graph, resources, settings, renderContext.sceneWorld.decals.textures);
                m_GBufferPass = new GBufferPass(graph, settings, InfinityMeshPasses.GBuffer, renderContext.sceneWorld.globalIllumination);
                m_MotionPass = new MotionPass(graph, resources, settings, InfinityMeshPasses.Motion);
                m_HalfResDownsamplePass = new HalfResDownsamplePass(graph, resources);
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
                m_RenderCapturePass = new RenderCapturePass(graph, resources);
                m_DebugViewPass = new DebugViewPass(graph, resources, renderContext.sceneWorld.globalIllumination);
#endif
                m_RayTracingScenePass = new RayTracingScenePass(graph, resources, renderContext.rayTracing);
                m_GlobalIlluminationPass = new GlobalIlluminationPass(graph, resources, renderContext.rayTracing, renderContext.atmosphereCache,
                    InfinityMeshPasses.GlobalIlluminationOccluder, renderContext.sceneWorld.globalIllumination.enabled);
                m_RTAOPass = new RTAOPass(graph, resources, renderContext.rayTracing
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
                    , m_RenderCapturePass
#endif
                    );
                m_GTAOPass = new GTAOPass(graph, resources
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
                    , m_RenderCapturePass
#endif
                    );
                m_ContactShadowPass = new ContactShadowPass(graph, resources);
                m_SSRPass = new SSRPass(graph, resources);
                m_SSGIPass = new SSGIPass(graph, resources);
                m_ShadowCasterCulling = new ShadowCasterCulling();
                m_CascadeShadowPass = new CascadeShadowPass(graph, settings, InfinityMeshPasses.Shadow);
                m_LocalShadowPass = new LocalShadowPass(graph, resources, settings, renderContext.sceneWorld.lights.shadowCache, InfinityMeshPasses.Shadow);
                m_ShadowMomentPass = new ShadowMomentPass(graph, resources, settings);
                m_DeferredShadingPass = new DeferredShadingPass(graph, resources, settings, renderContext.sceneWorld.globalIllumination);
                m_EmissivePass = new EmissivePass(graph, settings, InfinityMeshPasses.Emissive);
                m_ForwardPass = new ForwardPass(graph, settings, InfinityMeshPasses.Forward, renderContext.sceneWorld.globalIllumination);
                m_SubsurfacePass = new SubsurfacePass(graph, resources, settings);
                m_AtmosphericSkyFogPass = new AtmosphericSkyFogPass(graph, resources);
                m_TranslucentPass = new TranslucentPass(graph, settings, InfinityMeshPasses.TranslucentDepth,
                    InfinityMeshPasses.TranslucentT0, InfinityMeshPasses.TranslucentT1, InfinityMeshPasses.TranslucentT2, renderContext.sceneWorld.globalIllumination);
                m_VolumetricCloudPass = new VolumetricCloudPass(graph, resources);
                m_VolumetricFogPass = new VolumetricFogPass(graph, resources);
                m_FogCompositePass = new FogCompositePass(graph, resources, settings);
                m_ColorPyramidPass = new ColorPyramidPass(graph, resources);
                m_TemporalReconstructionPass = new TemporalReconstructionPass(graph, resources
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
                    , m_RenderCapturePass
#endif
                    );
                m_FinalOutputPass = new FinalOutputPass(graph, resources);
                m_PostProcessingPass = new PostProcessingPass(graph, resources, m_FinalOutputPass);
                m_UIOverlayPass = new UIOverlayPass(graph);
                m_UtilityPass = new UtilityPass(graph, resources, m_PostProcessingPass, m_UIOverlayPass, m_FinalOutputPass
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
                    , m_DebugViewPass, m_RenderCapturePass
#endif
                    );
            }
            catch (Exception constructionFailure)
            {
                // Pass-owned materials are destroyed before the base releases the render context.
                var failures = new List<Exception> { constructionFailure };
                if (m_DBufferPass != null)
                {
                    try { m_DBufferPass.Dispose(); }
                    catch (Exception cleanupFailure) { failures.Add(cleanupFailure); }
                }
                if (m_DeferredShadingPass != null)
                {
                    try { m_DeferredShadingPass.Dispose(); }
                    catch (Exception cleanupFailure) { failures.Add(cleanupFailure); }
                }
                try { ReleaseOwnedResources(); }
                catch (Exception cleanupFailure) { failures.Add(cleanupFailure); }
                if (failures.Count > 1) throw new AggregateException(failures);
                throw;
            }
        }

        // The frame's camera-independent pass list, run once before the cameras. Order is derived from the declared reads
        // and writes (R18).
        private protected override void RecordFrame(in FrameScopeContext context, CommandBuffer cmdBuffer)
        {
            // The ray tracing scene is built here only for a frame-scope reader: global illumination's Ray visibility or runtime
            // transport. Without one, the first camera pass that traces builds it, as before (P7).
            GlobalIlluminationModule globalIllumination = context.sceneWorld.globalIllumination;
            // Global illumination traces when its visibility backend may be Ray or it runs runtime transport.
            if (globalIllumination.enabled && (globalIllumination.settings.visibilityBackend != EVisibilityBackend.ShadowMap || globalIllumination.runtimeTransport))
            {
                using (PipelineCpuMarkers.s_RecordBuildRayTracingScene.Auto())
                {
                    m_RayTracingScenePass.BuildScene(context);
                }
            }
            using (PipelineCpuMarkers.s_RecordGlobalIllumination.Auto())
            {
                m_GlobalIlluminationPass.Record(context, cmdBuffer);
            }
        }

        // The camera's pass list in submission order. Each record call has its own CPU marker.
        private protected override void RecordCamera(in ViewContext context, CommandBuffer cmdBuffer)
        {
            // Shadow and light-loop constants are final once CullCamera built the lights; every pass of the
            // camera reads them from these two uniforms, uploaded ahead of the graph.
            using (PipelineCpuMarkers.s_RecordUploadCameraUniforms.Auto())
            using (new ProfilingScope(cmdBuffer, ProfilingSampler.Get(EPipelineProfileId.UploadCameraUniforms)))
            {
                LightingCameraState lightingState = context.state.GetLightingState();
                lightingState.shadowUniform.Upload(cmdBuffer, ShadowInputs.ResolveUniform(context, settings));
                lightingState.lightLoopUniform.Upload(cmdBuffer, LightTileMaskPass.ResolveLightLoopUniform(context));
                lightingState.reflectionUniform.Upload(cmdBuffer, context.reflections.ResolveUniform(context.features.ShouldRecord(EFrameFeature.ReflectionProbes)));
                lightingState.decalUniform.Upload(cmdBuffer, context.decals.ResolveUniform(context.features.ShouldRecord(EFrameFeature.DBuffer)));
                lightingState.analyticShadowUniform.Upload(cmdBuffer, context.analyticShadows.ResolveUniform(settings.enableAnalyticShadow && context.frameSettings.IsEnabled(EFrameSetting.AnalyticShadow)));
            }

            // PHASE 0: frame-constant async. Zero RG-resource inputs; submit first
            // so the whole geometry raster window can overlap them.
            using (PipelineCpuMarkers.s_RecordUploadLightData.Auto())
            {
                m_LightUploadPass.UploadLightData(context.lights);
            }
            using (PipelineCpuMarkers.s_RecordUploadAnalyticShadow.Auto())
            {
                m_AnalyticShadowPass.UploadAnalyticShadowData(context.analyticShadows);
            }
            using (PipelineCpuMarkers.s_RecordComputeLightCookies.Auto())
            {
                m_LightCookiePass.ComputeLightCookies(context);
            }
            using (PipelineCpuMarkers.s_RecordComputeReflectionProbes.Auto())
            {
                m_ReflectionProbePass.UploadReflectionData(context.reflections);
                m_ReflectionProbePass.ComputeReflectionProbes(context);
            }
            using (PipelineCpuMarkers.s_RecordUploadDecalData.Auto())
            {
                m_DBufferPass.UploadDecalData(context.decals);
            }
            using (PipelineCpuMarkers.s_RecordComputeCombineLuts.Auto())
            {
                m_CombineLutPass.ComputeCombineLuts(context, CombineLutParameterUtility.FromVolumeStack(context.volumes.filmTonemap, context.volumes.colorGrading));
            }
            using (PipelineCpuMarkers.s_RecordComputeAtmosphericLUT.Auto())
            {
                m_AtmosphericLUTPass.ComputeAtmosphericLUT(context);
            }
            using (PipelineCpuMarkers.s_RecordComputeShadingLookup.Auto())
            {
                m_ShadingLookupPass.ComputeShadingLookup(context);
            }
            using (PipelineCpuMarkers.s_RecordComputeTemporalColorPyramid.Auto())
            {
                m_TemporalColorSourcePass.ComputeTemporalColorPyramid(context);
            }

            // PHASE 1: geometry raster (shared depth attachment chain). Each pass creates its draw list from the mesh view it
            // receives (R18: the dependency is a parameter). Compile places the producer before that pass's native group, so
            // the producer does not split the group.
            MeshMotionBinding meshMotion;
            using (PipelineCpuMarkers.s_RecordPrepareMeshMotion.Auto())
            {
                meshMotion = context.state.GetMeshMotionState().history.Prepare(context.meshes.transformVersions.current, context.resetsHistory);
            }
            MeshMainViews meshViews;
            using (PipelineCpuMarkers.s_RecordCullMainMeshViews.Auto())
            {
                meshViews = m_MeshOcclusionPass.CullMainViews(context, meshMotion);
            }
            RGMeshDrawListHandle depthDrawListHandle;
            RGMeshDrawListHandle recoveryDrawListHandle = RGMeshDrawListHandle.InvalidHandle;
            using (PipelineCpuMarkers.s_RecordRasterDepth.Auto())
            {
                depthDrawListHandle = m_DepthPass.RasterDepth(context, meshViews.depthViewHandle);
            }
            // The early views test the Hi-Z of the depth just recorded, so they follow it.
            if (meshViews.twoStage)
            {
                MeshOccluder earlyOccluder;
                using (PipelineCpuMarkers.s_RecordCreateMeshEarlyOccluder.Auto())
                {
                    earlyOccluder = m_MeshOcclusionPass.CreateEarlyOccluder(context);
                }
                using (PipelineCpuMarkers.s_RecordCullEarlyMeshViews.Auto())
                {
                    meshViews = m_MeshOcclusionPass.CullEarlyViews(context, meshMotion, meshViews, earlyOccluder);
                }
                using (PipelineCpuMarkers.s_RecordRasterDepthRecovery.Auto())
                {
                    recoveryDrawListHandle = m_MeshOcclusionPass.RasterDepthRecovery(meshViews.recoveryViewHandle);
                }
            }
            using (PipelineCpuMarkers.s_RecordRasterDBuffer.Auto())
            {
                m_DBufferPass.RasterDBuffer(context);
            }
            using (PipelineCpuMarkers.s_RecordRasterGBuffer.Auto())
            {
                m_GBufferPass.RasterGBuffer(context, meshViews.mainViewHandle);
            }
            using (PipelineCpuMarkers.s_RecordRasterDirectDecals.Auto())
            {
                m_DBufferPass.RasterDirectDecals(context);
            }
            using (PipelineCpuMarkers.s_RecordRasterMotion.Auto())
            {
                m_MotionPass.RasterMotion(context, meshViews.mainViewHandle);
            }

            // PHASE 2: depth-derived async. ZBin stays here so fog/deferred can consume it.
            using (PipelineCpuMarkers.s_RecordComputeHiZ.Auto())
            {
                m_HiZPass.ComputeHiZ(context);
            }
            using (PipelineCpuMarkers.s_RecordComputeHalfResDownsample.Auto())
            {
                m_HalfResDownsamplePass.ComputeHalfResDownsample(context);
            }
            using (PipelineCpuMarkers.s_RecordComputeLightTileMask.Auto())
            {
                m_LightTileMaskPass.ComputeLightTileMask(context);
            }

            // Dispatch near-deadline AO/contact before the longer previous-color effects.
            // Their graphics-independent results can overlap the shadow raster window.
            using (PipelineCpuMarkers.s_RecordTraceOcclusion.Auto())
            {
                m_RTAOPass.TraceOcclusion(context);
            }
            using (PipelineCpuMarkers.s_RecordComputeGroundTruthOcclusion.Auto())
            {
                m_GTAOPass.ComputeGroundTruthOcclusion(context);
            }
            using (PipelineCpuMarkers.s_RecordComputeContactShadow.Auto())
            {
                m_ContactShadowPass.ComputeContactShadow(context);
            }
            // PHASE 3: shadow raster (longest ROP window).
            using (PipelineCpuMarkers.s_RecordCullShadowCasterSplits.Auto())
            {
                m_ShadowCasterCulling.CullShadowCasterSplits(context);
            }
            using (PipelineCpuMarkers.s_RecordRasterCascadeShadow.Auto())
            {
                m_CascadeShadowPass.RasterCascadeShadow(context);
            }
            using (PipelineCpuMarkers.s_RecordRasterLocalShadow.Auto())
            {
                m_LocalShadowPass.RasterLocalShadow(context);
            }
            using (PipelineCpuMarkers.s_RecordComputeShadowMoments.Auto())
            {
                m_ShadowMomentPass.ComputeShadowMoments(context);
            }

            // PHASE 6: previous-color screen-space effects, then deferred and forward shading, then skin scattering.
            // SSR and SSGI read only the GBuffer, depth, motion and history, and deferred and forward shading consume
            // them, so they record after the shadow window and before deferred shading. Recorded ahead of the shadows,
            // a device without async compute ran them inside the shadow window on the graphics queue.
            using (PipelineCpuMarkers.s_RecordComputeScreenSpaceReflection.Auto())
            {
                m_SSRPass.ComputeScreenSpaceReflection(context);
            }
            using (PipelineCpuMarkers.s_RecordComputeScreenSpaceIndirect.Auto())
            {
                m_SSGIPass.ComputeScreenSpaceIndirect(context);
            }
            using (PipelineCpuMarkers.s_RecordRasterReflections.Auto())
            {
                m_ReflectionProbePass.RasterReflections(context);
            }
            using (PipelineCpuMarkers.s_RecordRasterDeferredShading.Auto())
            {
                m_DeferredShadingPass.RasterDeferredShading(context);
            }
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
            using (PipelineCpuMarkers.s_RecordDeferredLightingCapture.Auto())
            {
                m_RenderCapturePass.RecordDeferredLightingCapture(context);
            }
#endif
            using (PipelineCpuMarkers.s_RecordRasterEmissive.Auto())
            {
                m_EmissivePass.RasterEmissive(context, meshViews.mainViewHandle);
            }
            using (PipelineCpuMarkers.s_RecordRasterForward.Auto())
            {
                m_ForwardPass.RasterForward(context, meshViews.mainViewHandle);
            }
            using (PipelineCpuMarkers.s_RecordRasterSubsurfaceScattering.Auto())
            {
                m_SubsurfacePass.RasterSubsurfaceScattering(context);
            }
            using (PipelineCpuMarkers.s_RecordComputeAtmosphericSkyAndFog.Auto())
            {
                m_AtmosphericSkyFogPass.ComputeAtmosphericSkyAndFog(context);
            }
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
            using (PipelineCpuMarkers.s_RecordLightingCapture.Auto())
            {
                m_RenderCapturePass.RecordLightingCapture(context);
            }
#endif

            // PHASE 7: T0 depth → Cloud/Fog → FogComposite → FoggedSceneColor → T0 → RefractionPyramid → T1 → T2
            using (PipelineCpuMarkers.s_RecordRasterTranslucentDepth.Auto())
            {
                m_TranslucentPass.RasterTranslucentDepth(context, meshViews.mainViewHandle);
            }
            using (PipelineCpuMarkers.s_RecordComputeVolumetricCloud.Auto())
            {
                m_VolumetricCloudPass.ComputeVolumetricCloud(context);
            }
            using (PipelineCpuMarkers.s_RecordComputeVolumetricFog.Auto())
            {
                m_VolumetricFogPass.ComputeVolumetricFog(context);
            }
            using (PipelineCpuMarkers.s_RecordComputeFogComposite.Auto())
            {
                m_FogCompositePass.ComputeFogComposite(context);
            }
            using (PipelineCpuMarkers.s_RecordRasterTranslucentT0.Auto())
            {
                m_TranslucentPass.RasterTranslucentT0(context, meshViews.mainViewHandle);
            }
            using (PipelineCpuMarkers.s_RecordComputeColorPyramid.Auto())
            {
                m_ColorPyramidPass.ComputeColorPyramid(context);
            }
            using (PipelineCpuMarkers.s_RecordRasterTranslucentT1.Auto())
            {
                m_TranslucentPass.RasterTranslucentT1(context, meshViews.mainViewHandle);
            }
            using (PipelineCpuMarkers.s_RecordRasterTranslucentT2.Auto())
            {
                m_TranslucentPass.RasterTranslucentT2(context, meshViews.mainViewHandle);
            }

            // PHASE 8: unified Temporal Reconstruction (TRC) + post.
            // Previews and probe faces have no temporal resolve; post reads FoggedSceneColor.
            m_TemporalReconstructionPass.ComputeTemporalReconstruction(context);
            using (PipelineCpuMarkers.s_RecordCameraOutput.Auto())
            {
                m_UtilityPass.RecordCameraOutput(context, depthDrawListHandle, recoveryDrawListHandle, m_DepthPass);
            }
        }

        // Pass-owned materials are destroyed before the base disposes the render context.
        protected override void Dispose(bool disposing)
        {
            Exception passFailure = null;
            if (disposing)
            {
                try { m_DBufferPass.Dispose(); }
                catch (Exception error) { passFailure = error; }
                try { m_DeferredShadingPass.Dispose(); }
                catch (Exception error) { passFailure ??= error; }
            }
            try
            {
                base.Dispose(disposing);
            }
            catch (Exception baseFailure) when (passFailure != null)
            {
                throw new AggregateException(passFailure, baseFailure);
            }
            if (passFailure != null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(passFailure).Throw();
            }
        }
    }
}
