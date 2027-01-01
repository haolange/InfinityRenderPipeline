using System.Runtime.InteropServices;
using UnityEngine;
using Unity.Mathematics;
using UnityEngine.Rendering;
using UnityEngine.Experimental.Rendering;
using InfinityTech.Rendering.RenderGraph;
using InfinityTech.Rendering.GPUResource;
using InfinityTech.Rendering.Volume;
using InfinityTech.Rendering;

namespace InfinityTech.Rendering.Pipeline
{
    // GPU-RECORD: CBV_SSGIParameters Shaders/Pass/ScreenSpace/Compute_ScreenSpaceIndirectDiffuse.compute
    [StructLayout(LayoutKind.Sequential)]
    internal struct SSGIParameters
    {
        public Vector4 resolution;
        public Vector4 traceResolution;
        public uint traceScale;
        public uint frameIndex;
        public uint previousFrameIndex;
        public float intensity;
        public uint hiZSteps;
        public uint traceFlags;
        public uint samples;
        public float temporalWeight;
        public float temporalClampScale;
        public float historyValid;
        public float previousIntensity;
        public float frameAngle;
    }

    // One 8x8 group traces its own pixels, then either full SVGF (temporal second-moment variance + 5-pass A-trous
    // with Pass 0 fed back to history) or TwoPhase (Wide 6m + Narrow 3m Poisson), followed by full-resolution upsample.
    internal static class SSGIPassUtilityData
    {
        internal static readonly int CBV_SSGIParametersID = Shader.PropertyToID("CBV_SSGIParameters");
        internal static readonly int SRV_CurrentID = Shader.PropertyToID("SRV_Current");
        internal static readonly int SRV_FilteredID = Shader.PropertyToID("SRV_Filtered");
        internal static readonly int UAV_FilteredID = Shader.PropertyToID("UAV_Filtered");
        internal static readonly int UAV_ConfidenceID = Shader.PropertyToID("UAV_SSGIConfidence");
        internal static readonly int SRV_OcclusionID = Shader.PropertyToID("SRV_Occlusion");
        internal static readonly int SSGI_SpatialStepID = Shader.PropertyToID("SSGI_SpatialStep");
        internal static readonly int SSGI_SpatialPassID = Shader.PropertyToID("SSGI_SpatialPass");
        internal static readonly ProfilingSampler SSGITraceSampler = new ProfilingSampler("Trace");
        internal static readonly ProfilingSampler SSGITemporalSampler = new ProfilingSampler("Temporal");
        internal static readonly ProfilingSampler SSGISpatialSampler = new ProfilingSampler("Spatial");
        internal static readonly ProfilingSampler SSGITemporalWideSampler = new ProfilingSampler("TemporalWide");
        internal static readonly ProfilingSampler SSGISpatialWideSampler = new ProfilingSampler("SpatialWide");
        internal static readonly ProfilingSampler SSGITemporalNarrowSampler = new ProfilingSampler("TemporalNarrow");
        internal static readonly ProfilingSampler SSGISpatialNarrowSampler = new ProfilingSampler("SpatialNarrow");
        internal static readonly ProfilingSampler SSGIUpsampleSampler = new ProfilingSampler("Upsample");
        internal static readonly int UAV_TraceRadianceID = Shader.PropertyToID("UAV_TraceRadiance");
        internal static readonly int UAV_TraceRadianceConfidenceID = Shader.PropertyToID("UAV_TraceRadianceConfidence");
        internal static readonly int SRV_CurrentConfidenceID = Shader.PropertyToID("SRV_CurrentConfidence");
        internal static readonly int SRV_HistoryRadianceConfidenceID = Shader.PropertyToID("SRV_HistoryRadianceConfidence");
        internal static readonly int UAV_TemporalConfidenceID = Shader.PropertyToID("UAV_TemporalConfidence");
        internal static readonly int SRV_TemporalConfidenceID = Shader.PropertyToID("SRV_TemporalConfidence");
        internal static readonly int UAV_FilteredConfidenceID = Shader.PropertyToID("UAV_FilteredConfidence");
        internal static readonly int SRV_FilteredConfidenceID = Shader.PropertyToID("SRV_FilteredConfidence");
        internal const string RayHitName = "SSGIRayHit";
        internal const string TraceRadianceName = "SSGITraceRadiance";
        internal const string TraceConfidenceName = "SSGITraceConfidence";
        internal const string HitDistanceName = "SSGIHitDistance";
        internal const string TemporalName = "SSGITemporal";
        internal const string TemporalConfidenceName = "SSGITemporalConfidence";
        internal const string TemporalNarrowName = "SSGITemporalNarrow";
        internal const string TemporalNarrowConfidenceName = "SSGITemporalNarrowConfidence";
        internal const string VarianceName = "SSGIVariance";
        internal const string FilteredName = "SSGIFiltered";
        internal const string FilteredConfidenceName = "SSGIFilteredConfidence";
        internal const string SpatialScratchName = "SSGISpatialScratch";
        internal const string SpatialScratchConfidenceName = "SSGISpatialScratchConfidence";
        internal const string SpatialVarianceAName = "SSGIVarianceScratchA";
        internal const string SpatialVarianceBName = "SSGIVarianceScratchB";
        internal const string OutputName = "SSGITexture";
        internal const string OutputConfidenceName = "SSGIConfidence";
        internal const string HistoryRadianceName = "HistorySSGIRadiance";
        internal const string HistoryConfidenceName = "HistorySSGIConfidence";
        internal const string HistoryVarianceName = "HistorySSGIVariance";
        internal const string HistoryNarrowName = "HistorySSGINarrow";
        internal const string HistoryNarrowConfidenceName = "HistorySSGINarrowConfidence";
        internal const int SpatialPasses = 5;
    }

    internal sealed class SSGIPass
    {
        private readonly RGBuilder m_RGBuilder;
        private readonly InfinityRenderPipelineResources m_Resources;
        internal SSGIPass(RGBuilder graph, InfinityRenderPipelineResources resources)
        {
            m_RGBuilder = graph;
            m_Resources = resources;
        }

        private struct SSGIPassData
        {
            public RGConstantsHandle parametersHandle;
            public int2 tileCount;
            public int traceKernel;
            public int temporalKernel;
            public int spatialKernel;
            public int spatialPoissonKernel;
            public int upsampleKernel;
            public int2 denoiseGroups;
            public int2 upsampleGroups;
            public ComputeShader ssgiShader;
            public Texture2D rankingTile;
            public Texture2D scramblingTile;
            public Texture2D owenScrambledSobol;
            public bool twoPhase;
            public bool hasAO;
            public LocalKeyword occlusionKeyword;
            public RGTextureHandle depthTextureHandle;
            public RGTextureHandle hiZTextureHandle;
            public RGTextureHandle hiZFurthestTextureHandle;
            public RGTextureHandle gBufferAHandle;
            public RGTextureHandle gBufferBHandle;
            public TemporalColorView temporalColor;
            public RGTextureHandle motionTextureHandle;
            public RGTextureHandle historyDepthHandle;
            public RGTextureHandle historyGBufferBHandle;
            public RGTextureHandle historyRadianceHandle;
            public RGTextureHandle historyConfidenceHandle;
            public RGTextureHandle historyVarianceHandle;
            public RGTextureHandle historyNarrowHandle;
            public RGTextureHandle historyNarrowConfidenceHandle;
            public RGTextureHandle occlusionHandle;
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
            public RGTextureHandle rayHitHandle;
            public bool captureRayHit;
            public int traceDebugKernel;
#endif
            public RGTextureHandle traceRadianceHandle;
            public RGTextureHandle traceConfidenceHandle;
            public RGTextureHandle hitDistanceHandle;
            public bool captureDistance;
            public LocalKeyword captureDistanceKeyword;
            public RGTextureHandle temporalHandle;
            public RGTextureHandle temporalConfidenceHandle;
            public RGTextureHandle varianceHandle;
            public RGTextureHandle pendingHistoryRadianceHandle;
            public RGTextureHandle pendingHistoryConfidenceHandle;
            public RGTextureHandle pendingHistoryVarianceHandle;
            public RGTextureHandle pendingHistoryNarrowHandle;
            public RGTextureHandle pendingHistoryNarrowConfidenceHandle;
            public RGTextureHandle temporalNarrowHandle;
            public RGTextureHandle temporalNarrowConfidenceHandle;
            public RGTextureHandle filteredHandle;
            public RGTextureHandle filteredConfidenceHandle;
            public RGTextureHandle spatialScratchHandle;
            public RGTextureHandle spatialScratchConfidenceHandle;
            public RGTextureHandle spatialVarianceAHandle;
            public RGTextureHandle spatialVarianceBHandle;
            public RGTextureHandle outputHandle;
            public RGTextureHandle outputConfidenceHandle;
        }

        internal void ComputeScreenSpaceIndirect(in ViewContext context)
        {
            if (!context.features.ShouldRecord(EFrameFeature.SSGI))
            {
                return;
            }

            SSGISettings settings = context.volumes.screenSpaceIndirectDiffuse.Resolve();
            bool twoPhase = settings.denoiseMode == ESSGIDenoiseMode.TwoPhase;
            int width = context.dimensions.internalSize.x;
            int height = context.dimensions.internalSize.y;
            int2 resolution = new int2(width, height);
            int2 traceResolution = ScreenSpaceTraceUtility.TraceSize(resolution, true);
            int workWidth = traceResolution.x, workHeight = traceResolution.y;
            const int divisor = 2;
            int2 tileCount = ScreenSpaceTraceUtility.TileCount(traceResolution);

#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
            var capture = RenderCaptureService.current;
            bool captureRayHit = capture != null && capture.CaptureThisFrame && capture.Captures(ECaptureBuffer.SSGIRayHit);
            RGTextureHandle rayHitHandle = captureRayHit ? m_RGBuilder.scoper.CreateAndRegisterTexture(InfinityShaderIDs.SSGIRayHitBuffer,
                SSRPassUtilityData.CreateDescriptor(workWidth, workHeight, SSGIPassUtilityData.RayHitName, GraphicsFormat.R32G32B32A32_SFloat, FilterMode.Point, divisor)) : default;
#endif
            RGTextureHandle traceRadianceHandle = m_RGBuilder.scoper.CreateAndRegisterTexture(InfinityShaderIDs.SSGITraceRadianceBuffer,
                ScreenSpaceRadiance.CreateDescriptor(workWidth, workHeight, SSGIPassUtilityData.TraceRadianceName, divisor));
            RGTextureHandle traceConfidenceHandle = m_RGBuilder.scoper.CreateAndRegisterTexture(InfinityShaderIDs.SSGITraceConfidenceBuffer,
                ScreenSpaceRadiance.CreateConfidenceDescriptor(workWidth, workHeight, SSGIPassUtilityData.TraceConfidenceName, divisor));
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
            bool captureDistance = capture != null && capture.CaptureThisFrame && capture.Captures(ECaptureBuffer.SSGIHitDistance);
            RGTextureHandle hitDistanceHandle = captureDistance ? m_RGBuilder.scoper.CreateAndRegisterTexture(InfinityShaderIDs.SSGIHitDistanceBuffer,
                SSRPassUtilityData.CreateDescriptor(workWidth, workHeight, SSGIPassUtilityData.HitDistanceName, GraphicsFormat.R32_SFloat, FilterMode.Point, divisor)) : default;
#else
            bool captureDistance = false;
            RGTextureHandle hitDistanceHandle = default;
#endif
            RGTextureHandle temporalHandle = m_RGBuilder.scoper.CreateAndRegisterTexture(InfinityShaderIDs.SSGITemporalBuffer,
                ScreenSpaceRadiance.CreateDescriptor(workWidth, workHeight, SSGIPassUtilityData.TemporalName, divisor));
            RGTextureHandle temporalConfidenceHandle = m_RGBuilder.scoper.CreateAndRegisterTexture(InfinityShaderIDs.SSGITemporalConfidenceBuffer,
                ScreenSpaceRadiance.CreateConfidenceDescriptor(workWidth, workHeight, SSGIPassUtilityData.TemporalConfidenceName, divisor));
            RGTextureHandle outputHandle = m_RGBuilder.scoper.CreateAndRegisterTexture(InfinityShaderIDs.SSGIBuffer,
                SSRPassUtilityData.CreateDescriptor(width, height, SSGIPassUtilityData.OutputName,
                    EffectivePipelineConfiguration.SceneColorFormat, FilterMode.Point));
            RGTextureHandle outputConfidenceHandle = m_RGBuilder.scoper.CreateAndRegisterTexture(InfinityShaderIDs.SSGIConfidenceBuffer,
                ScreenSpaceRadiance.CreateConfidenceDescriptor(width, height, SSGIPassUtilityData.OutputConfidenceName, 1, FilterMode.Point));

            TextureDescriptor historyRadianceDsc = ScreenSpaceRadiance.CreateDescriptor(workWidth, workHeight, SSGIPassUtilityData.HistoryRadianceName, divisor);
            TextureDescriptor historyConfidenceDsc = ScreenSpaceRadiance.CreateConfidenceDescriptor(workWidth, workHeight, SSGIPassUtilityData.HistoryConfidenceName, divisor);
            TextureDescriptor historyVarianceDsc = ScreenSpaceRadiance.CreateVarianceDescriptor(workWidth, workHeight, SSGIPassUtilityData.HistoryVarianceName, FilterMode.Bilinear, divisor);
            HistoryRead radianceRead = context.historyCache.Read(InfinityShaderIDs.HistorySSGIRadianceBuffer, historyRadianceDsc, context.resetsHistory);
            HistoryRead confidenceRead = context.historyCache.Read(InfinityShaderIDs.HistorySSGIConfidenceBuffer, historyConfidenceDsc, context.resetsHistory);
            HistoryRead varianceRead = context.historyCache.Read(InfinityShaderIDs.HistorySSGIVarianceBuffer, historyVarianceDsc, context.resetsHistory);
            RGTextureHandle historyRadianceHandle = m_RGBuilder.ImportTexture(radianceRead.textureHandle);
            RGTextureHandle historyConfidenceHandle = m_RGBuilder.ImportTexture(confidenceRead.textureHandle);
            RGTextureHandle historyVarianceHandle = m_RGBuilder.ImportTexture(varianceRead.textureHandle);
            RGTextureHandle pendingHistoryRadianceHandle = m_RGBuilder.ImportTexture(context.historyCache.GetWriteTexture(InfinityShaderIDs.HistorySSGIRadianceBuffer, historyRadianceDsc));
            RGTextureHandle pendingHistoryConfidenceHandle = m_RGBuilder.ImportTexture(context.historyCache.GetWriteTexture(InfinityShaderIDs.HistorySSGIConfidenceBuffer, historyConfidenceDsc));
            RGTextureHandle pendingHistoryVarianceHandle = m_RGBuilder.ImportTexture(context.historyCache.GetWriteTexture(InfinityShaderIDs.HistorySSGIVarianceBuffer, historyVarianceDsc));
            context.historyCache.MarkProduced(InfinityShaderIDs.HistorySSGIRadianceBuffer);
            context.historyCache.MarkProduced(InfinityShaderIDs.HistorySSGIConfidenceBuffer);
            context.historyCache.MarkProduced(InfinityShaderIDs.HistorySSGIVarianceBuffer);
            m_RGBuilder.scoper.RegisterTexture(InfinityShaderIDs.HistorySSGIRadianceBuffer, historyRadianceHandle);
            m_RGBuilder.scoper.RegisterTexture(InfinityShaderIDs.HistorySSGIVarianceBuffer, historyVarianceHandle);

            RGTextureHandle varianceHandle = default;
            RGTextureHandle filteredHandle = default;
            RGTextureHandle filteredConfidenceHandle = default;
            RGTextureHandle historyNarrowHandle = default;
            RGTextureHandle historyNarrowConfidenceHandle = default;
            RGTextureHandle pendingHistoryNarrowHandle = default;
            RGTextureHandle pendingHistoryNarrowConfidenceHandle = default;
            bool narrowHistoryValid = true;
            if (twoPhase)
            {
                TextureDescriptor historyNarrowDsc = ScreenSpaceRadiance.CreateDescriptor(workWidth, workHeight, SSGIPassUtilityData.HistoryNarrowName, divisor);
                TextureDescriptor historyNarrowConfidenceDsc = ScreenSpaceRadiance.CreateConfidenceDescriptor(workWidth, workHeight, SSGIPassUtilityData.HistoryNarrowConfidenceName, divisor);
                HistoryRead narrowRead = context.historyCache.Read(InfinityShaderIDs.HistorySSGINarrowBuffer, historyNarrowDsc, context.resetsHistory);
                HistoryRead narrowConfidenceRead = context.historyCache.Read(InfinityShaderIDs.HistorySSGINarrowConfidenceBuffer, historyNarrowConfidenceDsc, context.resetsHistory);
                narrowHistoryValid = narrowRead.valid && narrowConfidenceRead.valid;
                historyNarrowHandle = m_RGBuilder.ImportTexture(narrowRead.textureHandle);
                historyNarrowConfidenceHandle = m_RGBuilder.ImportTexture(narrowConfidenceRead.textureHandle);
                pendingHistoryNarrowHandle = m_RGBuilder.ImportTexture(context.historyCache.GetWriteTexture(InfinityShaderIDs.HistorySSGINarrowBuffer, historyNarrowDsc));
                pendingHistoryNarrowConfidenceHandle = m_RGBuilder.ImportTexture(context.historyCache.GetWriteTexture(InfinityShaderIDs.HistorySSGINarrowConfidenceBuffer, historyNarrowConfidenceDsc));
                context.historyCache.MarkProduced(InfinityShaderIDs.HistorySSGINarrowBuffer);
                context.historyCache.MarkProduced(InfinityShaderIDs.HistorySSGINarrowConfidenceBuffer);
                m_RGBuilder.scoper.RegisterTexture(InfinityShaderIDs.SSGIVarianceBuffer, pendingHistoryVarianceHandle);
                m_RGBuilder.scoper.RegisterTexture(InfinityShaderIDs.SSGIFilteredBuffer, pendingHistoryNarrowHandle);
                m_RGBuilder.scoper.RegisterTexture(InfinityShaderIDs.SSGIFilteredConfidenceBuffer, pendingHistoryNarrowConfidenceHandle);
            }
            else
            {
                varianceHandle = m_RGBuilder.scoper.CreateAndRegisterTexture(InfinityShaderIDs.SSGIVarianceBuffer,
                    ScreenSpaceRadiance.CreateVarianceDescriptor(workWidth, workHeight, SSGIPassUtilityData.VarianceName, FilterMode.Point, divisor));
                filteredHandle = m_RGBuilder.scoper.CreateAndRegisterTexture(InfinityShaderIDs.SSGIFilteredBuffer,
                    ScreenSpaceRadiance.CreateDescriptor(workWidth, workHeight, SSGIPassUtilityData.FilteredName, divisor));
                filteredConfidenceHandle = m_RGBuilder.scoper.CreateAndRegisterTexture(InfinityShaderIDs.SSGIFilteredConfidenceBuffer,
                    ScreenSpaceRadiance.CreateConfidenceDescriptor(workWidth, workHeight, SSGIPassUtilityData.FilteredConfidenceName, divisor));
            }

            ScreenSpaceCameraState ssState = context.state.GetScreenSpaceState();
            bool historyValid = ssState.acceptedSSGI && ssState.acceptedSSGIDenoiseMode == settings.denoiseMode
                && ssState.historyDepthValid && ssState.historyGBufferBValid
                && radianceRead.valid && confidenceRead.valid && varianceRead.valid && narrowHistoryValid;
            float previousIntensity = ssState.acceptedSSGIIntensity;
            ssState.ssgiDenoiseModeThisFrame = settings.denoiseMode;
            ssState.ssgiIntensityThisFrame = settings.intensity;
            RGTextureHandle historyDepthHandle = m_RGBuilder.scoper.QueryTexture(InfinityShaderIDs.HistoryDepthBuffer);
            RGTextureHandle historyGBufferBHandle = m_RGBuilder.scoper.QueryTexture(InfinityShaderIDs.HistoryGBufferB);
            bool hasAO = twoPhase && (context.features.ShouldRecord(EFrameFeature.GTAO) || context.features.ShouldRecord(EFrameFeature.RTAO));
            RGTextureHandle occlusionHandle = hasAO ? m_RGBuilder.scoper.QueryTexture(InfinityShaderIDs.OcclusionBuffer) : default;

            InfinityRenderPipelineRuntimeTextures textures = m_Resources.textures;

            {
                RGComputePassHandle<SSGIPassData> passHandle = m_RGBuilder.AddComputePass<SSGIPassData>(PipelineProfiles.Get(CustomSamplerId.ComputeScreenSpaceIndirect));
                ref SSGIPassData passData = ref passHandle.GetPassData();
                passData.parametersHandle = passHandle.WriteConstants(new SSGIParameters
                {
                    resolution = new Vector4(resolution.x, resolution.y, 1.0f / resolution.x, 1.0f / resolution.y),
                    traceResolution = new Vector4(traceResolution.x, traceResolution.y, 1.0f / traceResolution.x, 1.0f / traceResolution.y),
                    traceScale = 2,
                    frameIndex = (uint)context.cameraUniform.rawFrameIndex,
                    previousFrameIndex = (uint)ssState.acceptedSSGIFrameIndex,
                    intensity = settings.intensity,
                    hiZSteps = (uint)math.max(1, settings.hiZSteps),
                    traceFlags = (uint)((settings.traceBehind ? 1 : 0) | (settings.traceToward ? 2 : 0)),
                    samples = (uint)math.clamp(settings.samples, 1, 4),
                    temporalWeight = settings.temporalWeight,
                    temporalClampScale = settings.temporalClampScale,
                    historyValid = historyValid ? 1 : 0,
                    previousIntensity = previousIntensity,
                    frameAngle = (context.cameraUniform.rawFrameIndex & 63) * 2.39996323f
                });
                passData.tileCount = tileCount;
                passData.ssgiShader = m_Resources.shaders.ssgiShader;
                passData.traceKernel = m_Resources.kernels.ssgiTrace.index;
                passData.temporalKernel = m_Resources.kernels.ssgiTemporal.index;
                passData.spatialKernel = m_Resources.kernels.ssgiSpatial.index;
                passData.spatialPoissonKernel = m_Resources.kernels.ssgiSpatialPoisson.index;
                passData.upsampleKernel = m_Resources.kernels.ssgiUpsample.index;
                passData.denoiseGroups = new int2(m_Resources.kernels.ssgiTemporal.GroupsX(traceResolution.x), m_Resources.kernels.ssgiTemporal.GroupsY(traceResolution.y));
                passData.upsampleGroups = new int2(m_Resources.kernels.ssgiUpsample.GroupsX(resolution.x), m_Resources.kernels.ssgiUpsample.GroupsY(resolution.y));
                passData.rankingTile = textures.blueNoiseRankingTile;
                passData.scramblingTile = textures.blueNoiseScramblingTile;
                passData.owenScrambledSobol = textures.blueNoiseOwenScrambledSobol;
                passData.twoPhase = twoPhase;
                passData.hasAO = hasAO;
                passData.occlusionKeyword = m_Resources.kernels.ssgiOcclusion;

                passData.depthTextureHandle = passHandle.ReadTexture(m_RGBuilder.scoper.QueryTexture(InfinityShaderIDs.DepthBuffer));
                passData.hiZTextureHandle = passHandle.ReadTexture(m_RGBuilder.scoper.QueryTexture(InfinityShaderIDs.HiZClosestBuffer));
                passData.hiZFurthestTextureHandle = passHandle.ReadTexture(m_RGBuilder.scoper.QueryTexture(InfinityShaderIDs.HiZFurthestBuffer));
                passData.gBufferAHandle = passHandle.ReadTexture(m_RGBuilder.scoper.QueryTexture(InfinityShaderIDs.GBufferA));
                passData.gBufferBHandle = passHandle.ReadTexture(m_RGBuilder.scoper.QueryTexture(InfinityShaderIDs.GBufferB));
                passData.temporalColor = TemporalColorSourcePass.ReadTemporalColorView(passHandle, context.state.GetTemporalState().temporalColorView,
                    historyDepthHandle, ssState.historyDepthValid);
                passData.historyDepthHandle = passData.temporalColor.historyDepthHandle;
                passData.historyGBufferBHandle = passHandle.ReadTexture(historyGBufferBHandle);
                passData.motionTextureHandle = passHandle.ReadTexture(m_RGBuilder.scoper.QueryTexture(InfinityShaderIDs.MotionBuffer));
                passData.historyRadianceHandle = passHandle.ReadTexture(historyRadianceHandle);
                passData.historyConfidenceHandle = passHandle.ReadTexture(historyConfidenceHandle);
                passData.historyVarianceHandle = passHandle.ReadTexture(historyVarianceHandle);
                passData.historyNarrowHandle = twoPhase ? passHandle.ReadTexture(historyNarrowHandle) : default;
                passData.historyNarrowConfidenceHandle = twoPhase ? passHandle.ReadTexture(historyNarrowConfidenceHandle) : default;
                passData.occlusionHandle = hasAO ? passHandle.ReadTexture(occlusionHandle) : default;
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
                passData.captureRayHit = captureRayHit;
                passData.traceDebugKernel = m_Resources.kernels.ssgiTraceDebug.index;
                passData.rayHitHandle = captureRayHit ? passHandle.WriteTexture(rayHitHandle) : default;
#endif
                passData.traceRadianceHandle = passHandle.WriteTexture(traceRadianceHandle);
                passData.traceConfidenceHandle = passHandle.WriteTexture(traceConfidenceHandle);
                passData.captureDistance = captureDistance;
                passData.captureDistanceKeyword = m_Resources.kernels.ssgiCaptureDistance;
                passData.hitDistanceHandle = captureDistance ? passHandle.WriteTexture(hitDistanceHandle) : default;
                passData.temporalHandle = passHandle.WriteTexture(temporalHandle);
                passData.temporalConfidenceHandle = passHandle.WriteTexture(temporalConfidenceHandle);
                passData.pendingHistoryRadianceHandle = passHandle.WriteTexture(pendingHistoryRadianceHandle);
                passData.pendingHistoryConfidenceHandle = passHandle.WriteTexture(pendingHistoryConfidenceHandle);
                passData.pendingHistoryVarianceHandle = passHandle.WriteTexture(pendingHistoryVarianceHandle);
                if (twoPhase)
                {
                    passData.pendingHistoryNarrowHandle = passHandle.WriteTexture(pendingHistoryNarrowHandle);
                    passData.pendingHistoryNarrowConfidenceHandle = passHandle.WriteTexture(pendingHistoryNarrowConfidenceHandle);
                    passData.temporalNarrowHandle = passHandle.CreatePassLocalTexture(ScreenSpaceRadiance.CreateDescriptor(workWidth, workHeight, SSGIPassUtilityData.TemporalNarrowName, divisor));
                    passData.temporalNarrowConfidenceHandle = passHandle.CreatePassLocalTexture(ScreenSpaceRadiance.CreateConfidenceDescriptor(workWidth, workHeight, SSGIPassUtilityData.TemporalNarrowConfidenceName, divisor));
                    passData.spatialVarianceAHandle = passHandle.CreatePassLocalTexture(ScreenSpaceRadiance.CreateVarianceDescriptor(workWidth, workHeight, SSGIPassUtilityData.SpatialVarianceAName, FilterMode.Point, divisor));
                }
                else
                {
                    passData.varianceHandle = passHandle.WriteTexture(varianceHandle);
                    passData.filteredHandle = passHandle.WriteTexture(filteredHandle);
                    passData.filteredConfidenceHandle = passHandle.WriteTexture(filteredConfidenceHandle);
                    passData.spatialScratchHandle = passHandle.CreatePassLocalTexture(ScreenSpaceRadiance.CreateDescriptor(workWidth, workHeight, SSGIPassUtilityData.SpatialScratchName, divisor));
                    passData.spatialScratchConfidenceHandle = passHandle.CreatePassLocalTexture(ScreenSpaceRadiance.CreateConfidenceDescriptor(workWidth, workHeight, SSGIPassUtilityData.SpatialScratchConfidenceName, divisor));
                    passData.spatialVarianceAHandle = passHandle.CreatePassLocalTexture(ScreenSpaceRadiance.CreateVarianceDescriptor(workWidth, workHeight, SSGIPassUtilityData.SpatialVarianceAName, FilterMode.Point, divisor));
                    passData.spatialVarianceBHandle = passHandle.CreatePassLocalTexture(ScreenSpaceRadiance.CreateVarianceDescriptor(workWidth, workHeight, SSGIPassUtilityData.SpatialVarianceBName, FilterMode.Point, divisor));
                }
                passData.outputHandle = passHandle.WriteTexture(outputHandle);
                passData.outputConfidenceHandle = passHandle.WriteTexture(outputConfidenceHandle);

                passHandle.EnablePassCulling(false);
                passHandle.EnableAsyncCompute(true);
                passHandle.SetExecuteFunc((in SSGIPassData passData, in RGComputeEncoder cmdEncoder) =>
                {
                    ComputeShader shader = passData.ssgiShader;
                    int2 tileCount = passData.tileCount;
                    cmdEncoder.SetKeyword(shader, passData.captureDistanceKeyword, passData.captureDistance);
                    cmdEncoder.SetKeyword(shader, passData.occlusionKeyword, passData.hasAO);
                    cmdEncoder.SetComputeConstantBufferParam(shader, SSGIPassUtilityData.CBV_SSGIParametersID, passData.parametersHandle);

                    using (cmdEncoder.Profile(SSGIPassUtilityData.SSGITraceSampler))
                    {
                        int trace = passData.traceKernel;
    #if UNITY_EDITOR || UNITY_ENABLE_CHECKS
                        if (passData.captureRayHit)
                        {
                            trace = passData.traceDebugKernel;
                        }
    #endif
                        BindSSGISurface(cmdEncoder, shader, trace, passData);
                        cmdEncoder.SetComputeTextureParam(shader, trace, PassShaderIDs.SRV_GBufferA, passData.gBufferAHandle);
                        cmdEncoder.SetComputeTextureParam(shader, trace, PassShaderIDs.SRV_HiZClosestTexture, passData.hiZTextureHandle);
                        cmdEncoder.SetComputeTextureParam(shader, trace, SSRPassUtilityData.SRV_HiZFurthestTextureID, passData.hiZFurthestTextureHandle);
                        cmdEncoder.SetComputeTextureParam(shader, trace, PassShaderIDs.SRV_HistoryRadiance, passData.twoPhase ? passData.historyNarrowHandle : passData.historyRadianceHandle);
                        cmdEncoder.SetComputeTextureParam(shader, trace, SSGIPassUtilityData.SRV_HistoryRadianceConfidenceID, passData.twoPhase ? passData.historyNarrowConfidenceHandle : passData.historyConfidenceHandle);
                        cmdEncoder.SetComputeTextureParam(shader, trace, SSRPassUtilityData.RankingTileID, passData.rankingTile, TextureView.Whole(passData.rankingTile));
                        cmdEncoder.SetComputeTextureParam(shader, trace, SSRPassUtilityData.ScramblingTileID, passData.scramblingTile, TextureView.Whole(passData.scramblingTile));
                        cmdEncoder.SetComputeTextureParam(shader, trace, SSRPassUtilityData.OwenScrambledSobolID, passData.owenScrambledSobol, TextureView.Whole(passData.owenScrambledSobol));
    #if UNITY_EDITOR || UNITY_ENABLE_CHECKS
                        if (passData.captureRayHit)
                        {
                            cmdEncoder.SetComputeTextureParam(shader, trace, PassShaderIDs.UAV_RayHit, passData.rayHitHandle);
                        }
    #endif
                        TemporalColorSourcePass.BindTemporalColorView(cmdEncoder, shader, trace, passData.temporalColor);
                        cmdEncoder.SetComputeTextureParam(shader, trace, PassShaderIDs.SRV_MotionTexture, passData.motionTextureHandle);
                        cmdEncoder.SetComputeTextureParam(shader, trace, SSGIPassUtilityData.UAV_TraceRadianceID, passData.traceRadianceHandle);
                        cmdEncoder.SetComputeTextureParam(shader, trace, SSGIPassUtilityData.UAV_TraceRadianceConfidenceID, passData.traceConfidenceHandle);
                        if (passData.captureDistance)
                        {
                            cmdEncoder.SetComputeTextureParam(shader, trace, PassShaderIDs.UAV_HitDistance, passData.hitDistanceHandle);
                        }
                        cmdEncoder.DispatchCompute(shader, trace, tileCount.x, tileCount.y, 1);
                    }

                    int groupsX = passData.denoiseGroups.x;
                    int groupsY = passData.denoiseGroups.y;
                    int temporalKernel = passData.temporalKernel;
                    RGTextureHandle upsampleInputHandle;
                    RGTextureHandle upsampleConfidenceHandle;
                    if (passData.twoPhase)
                    {
                        DispatchSSGITemporal(cmdEncoder, shader, temporalKernel, SSGIPassUtilityData.SSGITemporalWideSampler,
                            passData.traceRadianceHandle, passData.traceConfidenceHandle,
                            passData.historyRadianceHandle, passData.historyConfidenceHandle, passData.historyVarianceHandle,
                            passData.temporalHandle, passData.temporalConfidenceHandle, passData.pendingHistoryVarianceHandle,
                            groupsX, groupsY, passData);

                        int poissonKernel = passData.spatialPoissonKernel;
                        DispatchSSGISpatialPoisson(cmdEncoder, shader, poissonKernel, SSGIPassUtilityData.SSGISpatialWideSampler, 0,
                            passData.temporalHandle, passData.temporalConfidenceHandle, passData.pendingHistoryVarianceHandle,
                            passData.pendingHistoryRadianceHandle, passData.pendingHistoryConfidenceHandle,
                            groupsX, groupsY, passData);

                        DispatchSSGITemporal(cmdEncoder, shader, temporalKernel, SSGIPassUtilityData.SSGITemporalNarrowSampler,
                            passData.pendingHistoryRadianceHandle, passData.pendingHistoryConfidenceHandle,
                            passData.historyNarrowHandle, passData.historyNarrowConfidenceHandle, passData.historyVarianceHandle,
                            passData.temporalNarrowHandle, passData.temporalNarrowConfidenceHandle, passData.spatialVarianceAHandle,
                            groupsX, groupsY, passData);

                        DispatchSSGISpatialPoisson(cmdEncoder, shader, poissonKernel, SSGIPassUtilityData.SSGISpatialNarrowSampler, 1,
                            passData.temporalNarrowHandle, passData.temporalNarrowConfidenceHandle, passData.spatialVarianceAHandle,
                            passData.pendingHistoryNarrowHandle, passData.pendingHistoryNarrowConfidenceHandle,
                            groupsX, groupsY, passData);

                        upsampleInputHandle = passData.pendingHistoryNarrowHandle;
                        upsampleConfidenceHandle = passData.pendingHistoryNarrowConfidenceHandle;
                    }
                    else
                    {
                        DispatchSSGITemporal(cmdEncoder, shader, temporalKernel, SSGIPassUtilityData.SSGITemporalSampler,
                            passData.traceRadianceHandle, passData.traceConfidenceHandle,
                            passData.historyRadianceHandle, passData.historyConfidenceHandle, passData.historyVarianceHandle,
                            passData.temporalHandle, passData.temporalConfidenceHandle, passData.varianceHandle,
                            groupsX, groupsY, passData);

                        int spatialKernel = passData.spatialKernel;
                        using (cmdEncoder.Profile(SSGIPassUtilityData.SSGISpatialSampler))
                        {
                            BindSSGISurface(cmdEncoder, shader, spatialKernel, passData);
                            // Pass 0 (step 1) feeds the recurrent history directly; larger strides (2, 4, 8, 16) stay in pass-local scratch.
                            for (int pass = 0; pass < SSGIPassUtilityData.SpatialPasses; ++pass)
                            {
                                RGTextureHandle inputColorHandle;
                                RGTextureHandle inputConfidenceHandle;
                                RGTextureHandle inputVarianceHandle;
                                RGTextureHandle outputColorHandle;
                                RGTextureHandle outputConfidenceHandle;
                                RGTextureHandle outputVarianceHandle;
                                if (pass == 0)
                                {
                                    inputColorHandle = passData.temporalHandle;
                                    inputConfidenceHandle = passData.temporalConfidenceHandle;
                                    inputVarianceHandle = passData.varianceHandle;
                                    outputColorHandle = passData.pendingHistoryRadianceHandle;
                                    outputConfidenceHandle = passData.pendingHistoryConfidenceHandle;
                                    outputVarianceHandle = passData.pendingHistoryVarianceHandle;
                                }
                                else
                                {
                                    inputColorHandle = pass == 1 ? passData.pendingHistoryRadianceHandle : ((pass & 1) == 1 ? passData.filteredHandle : passData.spatialScratchHandle);
                                    inputConfidenceHandle = pass == 1 ? passData.pendingHistoryConfidenceHandle : ((pass & 1) == 1 ? passData.filteredConfidenceHandle : passData.spatialScratchConfidenceHandle);
                                    inputVarianceHandle = pass == 1 ? passData.pendingHistoryVarianceHandle : ((pass & 1) == 1 ? passData.spatialVarianceBHandle : passData.spatialVarianceAHandle);
                                    bool writeScratch = (pass & 1) == 1;
                                    outputColorHandle = writeScratch ? passData.spatialScratchHandle : passData.filteredHandle;
                                    outputConfidenceHandle = writeScratch ? passData.spatialScratchConfidenceHandle : passData.filteredConfidenceHandle;
                                    outputVarianceHandle = writeScratch ? passData.spatialVarianceAHandle : passData.spatialVarianceBHandle;
                                }

                                cmdEncoder.SetComputeIntParam(shader, SSGIPassUtilityData.SSGI_SpatialStepID, 1 << pass);
                                cmdEncoder.SetComputeTextureParam(shader, spatialKernel, PassShaderIDs.SRV_Temporal, inputColorHandle);
                                cmdEncoder.SetComputeTextureParam(shader, spatialKernel, SSGIPassUtilityData.SRV_TemporalConfidenceID, inputConfidenceHandle);
                                cmdEncoder.SetComputeTextureParam(shader, spatialKernel, PassShaderIDs.SRV_Variance, inputVarianceHandle);
                                cmdEncoder.SetComputeTextureParam(shader, spatialKernel, SSGIPassUtilityData.UAV_FilteredID, outputColorHandle);
                                cmdEncoder.SetComputeTextureParam(shader, spatialKernel, SSGIPassUtilityData.UAV_FilteredConfidenceID, outputConfidenceHandle);
                                cmdEncoder.SetComputeTextureParam(shader, spatialKernel, PassShaderIDs.UAV_Variance, outputVarianceHandle);
                                cmdEncoder.DispatchCompute(shader, spatialKernel, groupsX, groupsY, 1);
                            }
                        }

                        upsampleInputHandle = passData.filteredHandle;
                        upsampleConfidenceHandle = passData.filteredConfidenceHandle;
                    }

                    using (cmdEncoder.Profile(SSGIPassUtilityData.SSGIUpsampleSampler))
                    {
                        int upsample = passData.upsampleKernel;
                        BindSSGISurface(cmdEncoder, shader, upsample, passData);
                        cmdEncoder.SetComputeTextureParam(shader, upsample, SSGIPassUtilityData.SRV_FilteredID, upsampleInputHandle);
                        cmdEncoder.SetComputeTextureParam(shader, upsample, SSGIPassUtilityData.SRV_FilteredConfidenceID, upsampleConfidenceHandle);
                        cmdEncoder.SetComputeTextureParam(shader, upsample, PassShaderIDs.UAV_Output, passData.outputHandle);
                        cmdEncoder.SetComputeTextureParam(shader, upsample, SSGIPassUtilityData.UAV_ConfidenceID, passData.outputConfidenceHandle);
                        cmdEncoder.DispatchCompute(shader, upsample, passData.upsampleGroups.x, passData.upsampleGroups.y, 1);
                    }
                });
            }

            context.features.MarkProduced(EFrameFeature.SSGI);
        }

        private static void DispatchSSGITemporal(in RGComputeEncoder cmdEncoder, ComputeShader shader, int kernel, ProfilingSampler marker,
            RGTextureHandle currentHandle, RGTextureHandle currentConfidenceHandle,
            RGTextureHandle historyHandle, RGTextureHandle historyConfidenceHandle, RGTextureHandle historyVarianceHandle,
            RGTextureHandle outputHandle, RGTextureHandle outputConfidenceHandle, RGTextureHandle outputVarianceHandle,
            int groupsX, int groupsY, in SSGIPassData passData)
        {
            using (cmdEncoder.Profile(marker))
            {
                BindSSGISurface(cmdEncoder, shader, kernel, passData);
                cmdEncoder.SetComputeTextureParam(shader, kernel, SSGIPassUtilityData.SRV_CurrentID, currentHandle);
                cmdEncoder.SetComputeTextureParam(shader, kernel, SSGIPassUtilityData.SRV_CurrentConfidenceID, currentConfidenceHandle);
                cmdEncoder.SetComputeTextureParam(shader, kernel, PassShaderIDs.SRV_MotionTexture, passData.motionTextureHandle);
                cmdEncoder.SetComputeTextureParam(shader, kernel, PassShaderIDs.SRV_HistoryDepthTexture, passData.historyDepthHandle);
                cmdEncoder.SetComputeTextureParam(shader, kernel, PassShaderIDs.SRV_HistoryGBufferTextureB, passData.historyGBufferBHandle);
                cmdEncoder.SetComputeTextureParam(shader, kernel, PassShaderIDs.SRV_HistoryRadiance, historyHandle);
                cmdEncoder.SetComputeTextureParam(shader, kernel, SSGIPassUtilityData.SRV_HistoryRadianceConfidenceID, historyConfidenceHandle);
                cmdEncoder.SetComputeTextureParam(shader, kernel, PassShaderIDs.SRV_HistoryVariance, historyVarianceHandle);
                cmdEncoder.SetComputeTextureParam(shader, kernel, PassShaderIDs.UAV_Temporal, outputHandle);
                cmdEncoder.SetComputeTextureParam(shader, kernel, SSGIPassUtilityData.UAV_TemporalConfidenceID, outputConfidenceHandle);
                cmdEncoder.SetComputeTextureParam(shader, kernel, PassShaderIDs.UAV_Variance, outputVarianceHandle);
                cmdEncoder.DispatchCompute(shader, kernel, groupsX, groupsY, 1);
            }
        }

        private static void DispatchSSGISpatialPoisson(in RGComputeEncoder cmdEncoder, ComputeShader shader, int kernel, ProfilingSampler marker, int spatialPass,
            RGTextureHandle inputHandle, RGTextureHandle inputConfidenceHandle, RGTextureHandle varianceHandle,
            RGTextureHandle outputHandle, RGTextureHandle outputConfidenceHandle,
            int groupsX, int groupsY, in SSGIPassData passData)
        {
            using (cmdEncoder.Profile(marker))
            {
                BindSSGISurface(cmdEncoder, shader, kernel, passData);
                cmdEncoder.SetComputeIntParam(shader, SSGIPassUtilityData.SSGI_SpatialPassID, spatialPass);
                cmdEncoder.SetComputeTextureParam(shader, kernel, PassShaderIDs.SRV_Temporal, inputHandle);
                cmdEncoder.SetComputeTextureParam(shader, kernel, SSGIPassUtilityData.SRV_TemporalConfidenceID, inputConfidenceHandle);
                cmdEncoder.SetComputeTextureParam(shader, kernel, PassShaderIDs.SRV_Variance, varianceHandle);
                if (passData.hasAO)
                {
                    cmdEncoder.SetComputeTextureParam(shader, kernel, SSGIPassUtilityData.SRV_OcclusionID, passData.occlusionHandle);
                }
                cmdEncoder.SetComputeTextureParam(shader, kernel, SSGIPassUtilityData.UAV_FilteredID, outputHandle);
                cmdEncoder.SetComputeTextureParam(shader, kernel, SSGIPassUtilityData.UAV_FilteredConfidenceID, outputConfidenceHandle);
                cmdEncoder.DispatchCompute(shader, kernel, groupsX, groupsY, 1);
            }
        }

        // Depth and GBuffer inputs shared by every kernel that tests or reconstructs the surface.
        private static void BindSSGISurface(in RGComputeEncoder cmdEncoder, ComputeShader shader, int kernel, in SSGIPassData passData)
        {
            cmdEncoder.SetComputeTextureParam(shader, kernel, PassShaderIDs.SRV_DepthTexture, passData.depthTextureHandle);
            cmdEncoder.SetComputeTextureParam(shader, kernel, PassShaderIDs.SRV_GBufferB, passData.gBufferBHandle);
        }
    }
}
