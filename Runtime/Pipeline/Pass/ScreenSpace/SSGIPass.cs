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
        public float frameAngle;
        public float temporalWeight;
        public float temporalClampScale;
        public float historyValid;
        public uint padding0;
    }

    // One 8x8 group traces its own pixels, then one temporal pass, a 3-pass variance-guided A-trous spatial pass, and a full-resolution upsample.
    internal static class SSGIPassUtilityData
    {
        internal static readonly int CBV_SSGIParametersID = Shader.PropertyToID("CBV_SSGIParameters");
        internal static readonly int SRV_CurrentID = Shader.PropertyToID("SRV_Current");
        internal static readonly int SRV_FilteredID = Shader.PropertyToID("SRV_Filtered");
        internal static readonly int UAV_FilteredID = Shader.PropertyToID("UAV_Filtered");
        internal static readonly int UAV_ConfidenceID = Shader.PropertyToID("UAV_SSGIConfidence");
        internal static readonly int SSGI_SpatialStepID = Shader.PropertyToID("SSGI_SpatialStep");
        internal static readonly ProfilingSampler SSGITraceSampler = new ProfilingSampler("SSGI_Trace");
        internal static readonly ProfilingSampler SSGITemporalSampler = new ProfilingSampler("SSGI_Temporal");
        internal static readonly ProfilingSampler SSGISpatialSampler = new ProfilingSampler("SSGI_Spatial");
        internal static readonly ProfilingSampler SSGIUpsampleSampler = new ProfilingSampler("SSGI_Upsample");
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
        internal const string TemporalName = "SSGITemporal";
        internal const string AgeName = "SSGIAge";
        internal const string OutputName = "SSGITexture";
        internal const string HistoryRadianceName = "HistorySSGIRadiance";
        internal const string HistoryAgeName = "HistorySSGIAge";
        internal const int SpatialPasses = 3;
    }

    internal sealed class SSGIPass
    {
        readonly RGBuilder m_RGBuilder;
        readonly InfinityRenderPipelineResources m_Resources;
        internal SSGIPass(RGBuilder graph, InfinityRenderPipelineResources resources)
        {
            m_RGBuilder = graph;
            m_Resources = resources;
        }

        struct SSGIPassData
        {
            public RGConstantsHandle parametersHandle;
            public int2 tileCount;
            public int traceKernel;
            public int temporalKernel;
            public int spatialKernel;
            public int upsampleKernel;
            public int2 denoiseGroups;
            public int2 upsampleGroups;
            public ComputeShader ssgiShader;
            public Texture2D rankingTile;
            public Texture2D scramblingTile;
            public Texture2D owenScrambledSobol;
            public RGTextureHandle depthTextureHandle;
            public RGTextureHandle hiZTextureHandle;
            public RGTextureHandle hiZFurthestTextureHandle;
            public RGTextureHandle gBufferBHandle;
            public TemporalColorView temporalColor;
            public RGTextureHandle motionTextureHandle;
            public RGTextureHandle historyDepthHandle;
            public RGTextureHandle historyGBufferBHandle;
            public RGTextureHandle historyRadianceHandle;
            public RGTextureHandle historyConfidenceHandle;
            public RGTextureHandle historyAgeHandle;
            public RGTextureHandle historyVarianceHandle;
#if UNITY_EDITOR || DEVELOPMENT_BUILD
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
            public RGTextureHandle ageHandle;
            public RGTextureHandle varianceHandle;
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
            int width = context.dimensions.internalSize.x;
            int height = context.dimensions.internalSize.y;
            int2 resolution = new int2(width, height);
            int2 traceResolution = ScreenSpaceTraceUtility.TraceSize(resolution, true);
            int workWidth = traceResolution.x, workHeight = traceResolution.y;
            const int divisor = 2;
            int2 tileCount = ScreenSpaceTraceUtility.TileCount(traceResolution);

#if UNITY_EDITOR || DEVELOPMENT_BUILD
            var capture = RenderCaptureService.current;
            bool captureRayHit = capture != null && capture.CaptureThisFrame && capture.Captures(ECaptureBuffer.SSGIRayHit);
            RGTextureHandle rayHitHandle = captureRayHit ? m_RGBuilder.scoper.CreateAndRegisterTexture(InfinityShaderIDs.SSGIRayHitBuffer,
                SSRPassUtilityData.CreateDescriptor(workWidth, workHeight, SSGIPassUtilityData.RayHitName, GraphicsFormat.R32G32B32A32_SFloat, FilterMode.Point, divisor)) : default;
#endif
            RGTextureHandle traceRadianceHandle = m_RGBuilder.scoper.CreateAndRegisterTexture(InfinityShaderIDs.SSGITraceRadianceBuffer,
                ScreenSpaceRadiance.CreateDescriptor(workWidth, workHeight, SSGIPassUtilityData.TraceRadianceName, divisor));
            RGTextureHandle traceConfidenceHandle = m_RGBuilder.scoper.CreateAndRegisterTexture(InfinityShaderIDs.SSGITraceConfidenceBuffer,
                ScreenSpaceRadiance.CreateConfidenceDescriptor(workWidth, workHeight, "SSGITraceConfidence", divisor));
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            bool captureDistance = capture != null && capture.CaptureThisFrame && capture.Captures(ECaptureBuffer.SSGIHitDistance);
            RGTextureHandle hitDistanceHandle = captureDistance ? m_RGBuilder.scoper.CreateAndRegisterTexture(InfinityShaderIDs.SSGIHitDistanceBuffer,
                SSRPassUtilityData.CreateDescriptor(workWidth, workHeight, "SSGIHitDistance", GraphicsFormat.R32_SFloat, FilterMode.Point, divisor)) : default;
#else
            bool captureDistance = false;
            RGTextureHandle hitDistanceHandle = default;
#endif
            RGTextureHandle filteredHandle = m_RGBuilder.scoper.CreateAndRegisterTexture(InfinityShaderIDs.SSGIFilteredBuffer,
                ScreenSpaceRadiance.CreateDescriptor(workWidth, workHeight, "SSGIFiltered", divisor));
            RGTextureHandle filteredConfidenceHandle = m_RGBuilder.scoper.CreateAndRegisterTexture(InfinityShaderIDs.SSGIFilteredConfidenceBuffer,
                ScreenSpaceRadiance.CreateConfidenceDescriptor(workWidth, workHeight, "SSGIFilteredConfidence", divisor));
            RGTextureHandle outputHandle = m_RGBuilder.scoper.CreateAndRegisterTexture(InfinityShaderIDs.SSGIBuffer,
                SSRPassUtilityData.CreateDescriptor(width, height, SSGIPassUtilityData.OutputName,
                    EffectivePipelineConfiguration.SceneColorFormat, FilterMode.Point));
            RGTextureHandle outputConfidenceHandle = m_RGBuilder.scoper.CreateAndRegisterTexture(InfinityShaderIDs.SSGIConfidenceBuffer,
                SSRPassUtilityData.CreateDescriptor(width, height, "SSGIConfidence", GraphicsFormat.R16_SFloat, FilterMode.Point));
            TextureDescriptor historyRadianceDsc = ScreenSpaceRadiance.CreateDescriptor(workWidth, workHeight, SSGIPassUtilityData.HistoryRadianceName, divisor);
            TextureDescriptor historyConfidenceDsc = ScreenSpaceRadiance.CreateConfidenceDescriptor(workWidth, workHeight, "HistorySSGIConfidence", divisor);
            TextureDescriptor historyAgeDsc = SSRPassUtilityData.CreateDescriptor(workWidth, workHeight, SSGIPassUtilityData.HistoryAgeName, GraphicsFormat.R8_UNorm, FilterMode.Point, divisor);
            TextureDescriptor historyVarianceDsc = SSRPassUtilityData.CreateDescriptor(workWidth, workHeight, "HistorySSGIVariance", GraphicsFormat.R16_SFloat, FilterMode.Bilinear, divisor);
            HistoryRead radianceRead = context.historyCache.Read(InfinityShaderIDs.HistorySSGIRadianceBuffer, historyRadianceDsc, context.resetsHistory);
            HistoryRead confidenceRead = context.historyCache.Read(InfinityShaderIDs.HistorySSGIConfidenceBuffer, historyConfidenceDsc, context.resetsHistory);
            HistoryRead ageRead = context.historyCache.Read(InfinityShaderIDs.HistorySSGIAgeBuffer, historyAgeDsc, context.resetsHistory);
            HistoryRead varianceRead = context.historyCache.Read(InfinityShaderIDs.HistorySSGIVarianceBuffer, historyVarianceDsc, context.resetsHistory);
            RGTextureHandle historyRadianceHandle = m_RGBuilder.ImportTexture(radianceRead.textureHandle);
            RGTextureHandle historyConfidenceHandle = m_RGBuilder.ImportTexture(confidenceRead.textureHandle);
            RGTextureHandle historyAgeHandle = m_RGBuilder.ImportTexture(ageRead.textureHandle);
            RGTextureHandle historyVarianceHandle = m_RGBuilder.ImportTexture(varianceRead.textureHandle);
            RGTextureHandle temporalHandle = m_RGBuilder.ImportTexture(context.historyCache.GetWriteTexture(InfinityShaderIDs.HistorySSGIRadianceBuffer, historyRadianceDsc));
            RGTextureHandle temporalConfidenceHandle = m_RGBuilder.ImportTexture(context.historyCache.GetWriteTexture(InfinityShaderIDs.HistorySSGIConfidenceBuffer, historyConfidenceDsc));
            RGTextureHandle ageHandle = m_RGBuilder.ImportTexture(context.historyCache.GetWriteTexture(InfinityShaderIDs.HistorySSGIAgeBuffer, historyAgeDsc));
            RGTextureHandle varianceHandle = m_RGBuilder.ImportTexture(context.historyCache.GetWriteTexture(InfinityShaderIDs.HistorySSGIVarianceBuffer, historyVarianceDsc));
            m_RGBuilder.scoper.RegisterTexture(InfinityShaderIDs.SSGITemporalBuffer, temporalHandle);
            m_RGBuilder.scoper.RegisterTexture(InfinityShaderIDs.SSGITemporalConfidenceBuffer, temporalConfidenceHandle);
            m_RGBuilder.scoper.RegisterTexture(InfinityShaderIDs.SSGIAgeBuffer, ageHandle);
            m_RGBuilder.scoper.RegisterTexture(InfinityShaderIDs.SSGIVarianceBuffer, varianceHandle);
            context.historyCache.MarkProduced(InfinityShaderIDs.HistorySSGIRadianceBuffer);
            context.historyCache.MarkProduced(InfinityShaderIDs.HistorySSGIConfidenceBuffer);
            context.historyCache.MarkProduced(InfinityShaderIDs.HistorySSGIAgeBuffer);
            context.historyCache.MarkProduced(InfinityShaderIDs.HistorySSGIVarianceBuffer);
            m_RGBuilder.scoper.RegisterTexture(InfinityShaderIDs.HistorySSGIRadianceBuffer, historyRadianceHandle);
            m_RGBuilder.scoper.RegisterTexture(InfinityShaderIDs.HistorySSGIAgeBuffer, historyAgeHandle);
            m_RGBuilder.scoper.RegisterTexture(InfinityShaderIDs.HistorySSGIVarianceBuffer, historyVarianceHandle);
            ScreenSpaceCameraState ssState = context.state.GetScreenSpaceState();
            bool historyValid = ssState.acceptedSSGI && ssState.historyDepthValid && ssState.historyGBufferBValid
                && radianceRead.valid && confidenceRead.valid && ageRead.valid && varianceRead.valid;
            RGTextureHandle historyDepthHandle = m_RGBuilder.scoper.QueryTexture(InfinityShaderIDs.HistoryDepthBuffer);
            RGTextureHandle historyGBufferBHandle = m_RGBuilder.scoper.QueryTexture(InfinityShaderIDs.HistoryGBufferB);

            InfinityRenderPipelineRuntimeTextures textures = m_Resources.textures;

            {
                RGComputePassHandle<SSGIPassData> passHandle = m_RGBuilder.AddComputePass<SSGIPassData>(ProfilingSampler.Get(CustomSamplerId.ComputeScreenSpaceIndirect));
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
                    frameAngle = (context.cameraUniform.rawFrameIndex & 63) * 2.39996323f,
                    temporalWeight = settings.temporalWeight,
                    temporalClampScale = settings.temporalClampScale,
                    historyValid = historyValid ? 1 : 0
                });
                passData.tileCount = tileCount;
                passData.ssgiShader = m_Resources.shaders.ssgiShader;
                passData.traceKernel = m_Resources.kernels.ssgiTrace.index;
                passData.temporalKernel = m_Resources.kernels.ssgiTemporal.index;
                passData.spatialKernel = m_Resources.kernels.ssgiSpatial.index;
                passData.upsampleKernel = m_Resources.kernels.ssgiUpsample.index;
                passData.denoiseGroups = new int2(m_Resources.kernels.ssgiTemporal.GroupsX(traceResolution.x), m_Resources.kernels.ssgiTemporal.GroupsY(traceResolution.y));
                passData.upsampleGroups = new int2(m_Resources.kernels.ssgiUpsample.GroupsX(resolution.x), m_Resources.kernels.ssgiUpsample.GroupsY(resolution.y));
                passData.rankingTile = textures.blueNoiseRankingTile;
                passData.scramblingTile = textures.blueNoiseScramblingTile;
                passData.owenScrambledSobol = textures.blueNoiseOwenScrambledSobol;

                passData.depthTextureHandle = passHandle.ReadTexture(m_RGBuilder.scoper.QueryTexture(InfinityShaderIDs.DepthBuffer));
                passData.hiZTextureHandle = passHandle.ReadTexture(m_RGBuilder.scoper.QueryTexture(InfinityShaderIDs.HiZClosestBuffer));
                passData.hiZFurthestTextureHandle = passHandle.ReadTexture(m_RGBuilder.scoper.QueryTexture(InfinityShaderIDs.HiZFurthestBuffer));
                passData.gBufferBHandle = passHandle.ReadTexture(m_RGBuilder.scoper.QueryTexture(InfinityShaderIDs.GBufferB));
                passData.temporalColor = TemporalColorSourcePass.ReadTemporalColorView(passHandle, context.state.GetTemporalState().temporalColorView,
                    historyDepthHandle, ssState.historyDepthValid);
                passData.historyDepthHandle = passData.temporalColor.historyDepthHandle;
                passData.historyGBufferBHandle = passHandle.ReadTexture(historyGBufferBHandle);
                passData.motionTextureHandle = passHandle.ReadTexture(m_RGBuilder.scoper.QueryTexture(InfinityShaderIDs.MotionBuffer));
                passData.historyRadianceHandle = passHandle.ReadTexture(historyRadianceHandle);
                passData.historyConfidenceHandle = passHandle.ReadTexture(historyConfidenceHandle);
                passData.historyAgeHandle = passHandle.ReadTexture(historyAgeHandle);
                passData.historyVarianceHandle = passHandle.ReadTexture(historyVarianceHandle);
#if UNITY_EDITOR || DEVELOPMENT_BUILD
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
                passData.ageHandle = passHandle.WriteTexture(ageHandle);
                passData.varianceHandle = passHandle.WriteTexture(varianceHandle);
                passData.filteredHandle = passHandle.WriteTexture(filteredHandle);
                passData.filteredConfidenceHandle = passHandle.WriteTexture(filteredConfidenceHandle);
                passData.spatialScratchHandle = passHandle.CreatePassLocalTexture(ScreenSpaceRadiance.CreateDescriptor(workWidth, workHeight, "SSGISpatialScratch", divisor));
                passData.spatialScratchConfidenceHandle = passHandle.CreatePassLocalTexture(ScreenSpaceRadiance.CreateConfidenceDescriptor(workWidth, workHeight, "SSGISpatialScratchConfidence", divisor));
                passData.spatialVarianceAHandle = passHandle.CreatePassLocalTexture(SSRPassUtilityData.CreateDescriptor(workWidth, workHeight, "SSGIVarianceScratchA", GraphicsFormat.R16_SFloat, FilterMode.Point, divisor));
                passData.spatialVarianceBHandle = passHandle.CreatePassLocalTexture(SSRPassUtilityData.CreateDescriptor(workWidth, workHeight, "SSGIVarianceScratchB", GraphicsFormat.R16_SFloat, FilterMode.Point, divisor));
                passData.outputHandle = passHandle.WriteTexture(outputHandle);
                passData.outputConfidenceHandle = passHandle.WriteTexture(outputConfidenceHandle);

                passHandle.EnablePassCulling(false);
                passHandle.EnableAsyncCompute(true);
                passHandle.SetExecuteFunc((in SSGIPassData passData, in RGComputeEncoder cmdEncoder) =>
                {
                    ComputeShader shader = passData.ssgiShader;
                    int2 tileCount = passData.tileCount;
                    cmdEncoder.SetKeyword(shader, passData.captureDistanceKeyword, passData.captureDistance);
                    cmdEncoder.SetComputeConstantBufferParam(shader, SSGIPassUtilityData.CBV_SSGIParametersID, passData.parametersHandle);

                    cmdEncoder.BeginSample(SSGIPassUtilityData.SSGITraceSampler);
                    int trace = passData.traceKernel;
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                    if (passData.captureRayHit)
                    {
                        trace = passData.traceDebugKernel;
                    }
#endif
                    BindSSGISurface(cmdEncoder, shader, trace, passData);
                    cmdEncoder.SetComputeTextureParam(shader, trace, PassShaderIDs.SRV_HiZClosestTexture, passData.hiZTextureHandle);
                    cmdEncoder.SetComputeTextureParam(shader, trace, SSRPassUtilityData.SRV_HiZFurthestTextureID, passData.hiZFurthestTextureHandle);
                    cmdEncoder.SetComputeTextureParam(shader, trace, SSRPassUtilityData.RankingTileID, passData.rankingTile, TextureView.Whole(passData.rankingTile));
                    cmdEncoder.SetComputeTextureParam(shader, trace, SSRPassUtilityData.ScramblingTileID, passData.scramblingTile, TextureView.Whole(passData.scramblingTile));
                    cmdEncoder.SetComputeTextureParam(shader, trace, SSRPassUtilityData.OwenScrambledSobolID, passData.owenScrambledSobol, TextureView.Whole(passData.owenScrambledSobol));
#if UNITY_EDITOR || DEVELOPMENT_BUILD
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
                    cmdEncoder.EndSample(SSGIPassUtilityData.SSGITraceSampler);

                    int groupsX = passData.denoiseGroups.x;
                    int groupsY = passData.denoiseGroups.y;
                    int temporalKernel = passData.temporalKernel;
                    cmdEncoder.BeginSample(SSGIPassUtilityData.SSGITemporalSampler);
                    BindSSGISurface(cmdEncoder, shader, temporalKernel, passData);
                    cmdEncoder.SetComputeTextureParam(shader, temporalKernel, SSGIPassUtilityData.SRV_CurrentID, passData.traceRadianceHandle);
                    cmdEncoder.SetComputeTextureParam(shader, temporalKernel, SSGIPassUtilityData.SRV_CurrentConfidenceID, passData.traceConfidenceHandle);
                    cmdEncoder.SetComputeTextureParam(shader, temporalKernel, PassShaderIDs.SRV_MotionTexture, passData.motionTextureHandle);
                    cmdEncoder.SetComputeTextureParam(shader, temporalKernel, PassShaderIDs.SRV_HistoryDepthTexture, passData.historyDepthHandle);
                    cmdEncoder.SetComputeTextureParam(shader, temporalKernel, PassShaderIDs.SRV_HistoryGBufferTextureB, passData.historyGBufferBHandle);
                    cmdEncoder.SetComputeTextureParam(shader, temporalKernel, PassShaderIDs.SRV_HistoryRadiance, passData.historyRadianceHandle);
                    cmdEncoder.SetComputeTextureParam(shader, temporalKernel, SSGIPassUtilityData.SRV_HistoryRadianceConfidenceID, passData.historyConfidenceHandle);
                    cmdEncoder.SetComputeTextureParam(shader, temporalKernel, PassShaderIDs.SRV_HistoryAge, passData.historyAgeHandle);
                    cmdEncoder.SetComputeTextureParam(shader, temporalKernel, PassShaderIDs.SRV_HistoryVariance, passData.historyVarianceHandle);
                    cmdEncoder.SetComputeTextureParam(shader, temporalKernel, PassShaderIDs.UAV_Temporal, passData.temporalHandle);
                    cmdEncoder.SetComputeTextureParam(shader, temporalKernel, SSGIPassUtilityData.UAV_TemporalConfidenceID, passData.temporalConfidenceHandle);
                    cmdEncoder.SetComputeTextureParam(shader, temporalKernel, PassShaderIDs.UAV_Age, passData.ageHandle);
                    cmdEncoder.SetComputeTextureParam(shader, temporalKernel, PassShaderIDs.UAV_Variance, passData.varianceHandle);
                    cmdEncoder.DispatchCompute(shader, temporalKernel, groupsX, groupsY, 1);
                    cmdEncoder.EndSample(SSGIPassUtilityData.SSGITemporalSampler);

                    int spatialKernel = passData.spatialKernel;
                    cmdEncoder.BeginSample(SSGIPassUtilityData.SSGISpatialSampler);
                    BindSSGISurface(cmdEncoder, shader, spatialKernel, passData);
                    for (int pass = 0; pass < SSGIPassUtilityData.SpatialPasses; ++pass)
                    {
                        int remaining = SSGIPassUtilityData.SpatialPasses - 1 - pass;
                        bool writeFinal = remaining == 0;
                        bool writeScratch = remaining == 1;
                        RGTextureHandle inputColorHandle = pass == 0
                            ? passData.temporalHandle
                            : ((remaining + 1) % 2 == 1 ? passData.spatialScratchHandle : passData.filteredHandle);
                        RGTextureHandle inputConfidenceHandle = pass == 0
                            ? passData.temporalConfidenceHandle
                            : ((remaining + 1) % 2 == 1 ? passData.spatialScratchConfidenceHandle : passData.filteredConfidenceHandle);
                        RGTextureHandle outputColorHandle = writeFinal
                            ? passData.filteredHandle
                            : (writeScratch ? passData.spatialScratchHandle : passData.filteredHandle);
                        RGTextureHandle outputConfidenceHandle = writeFinal
                            ? passData.filteredConfidenceHandle
                            : (writeScratch ? passData.spatialScratchConfidenceHandle : passData.filteredConfidenceHandle);
                        RGTextureHandle inputVarianceHandle = pass == 0
                            ? passData.varianceHandle
                            : (pass % 2 == 1 ? passData.spatialVarianceAHandle : passData.spatialVarianceBHandle);
                        RGTextureHandle outputVarianceHandle = pass % 2 == 0 ? passData.spatialVarianceAHandle : passData.spatialVarianceBHandle;

                        cmdEncoder.SetComputeIntParam(shader, SSGIPassUtilityData.SSGI_SpatialStepID, 1 << pass);
                        cmdEncoder.SetComputeTextureParam(shader, spatialKernel, PassShaderIDs.SRV_Temporal, inputColorHandle);
                        cmdEncoder.SetComputeTextureParam(shader, spatialKernel, SSGIPassUtilityData.SRV_TemporalConfidenceID, inputConfidenceHandle);
                        cmdEncoder.SetComputeTextureParam(shader, spatialKernel, PassShaderIDs.SRV_Variance, inputVarianceHandle);
                        cmdEncoder.SetComputeTextureParam(shader, spatialKernel, SSGIPassUtilityData.UAV_FilteredID, outputColorHandle);
                        cmdEncoder.SetComputeTextureParam(shader, spatialKernel, SSGIPassUtilityData.UAV_FilteredConfidenceID, outputConfidenceHandle);
                        cmdEncoder.SetComputeTextureParam(shader, spatialKernel, PassShaderIDs.UAV_Variance, outputVarianceHandle);
                        cmdEncoder.DispatchCompute(shader, spatialKernel, groupsX, groupsY, 1);
                    }
                    cmdEncoder.EndSample(SSGIPassUtilityData.SSGISpatialSampler);

                    cmdEncoder.BeginSample(SSGIPassUtilityData.SSGIUpsampleSampler);
                    int upsample = passData.upsampleKernel;
                    BindSSGISurface(cmdEncoder, shader, upsample, passData);
                    cmdEncoder.SetComputeTextureParam(shader, upsample, SSGIPassUtilityData.SRV_FilteredID, passData.filteredHandle);
                    cmdEncoder.SetComputeTextureParam(shader, upsample, SSGIPassUtilityData.SRV_FilteredConfidenceID, passData.filteredConfidenceHandle);
                    cmdEncoder.SetComputeTextureParam(shader, upsample, PassShaderIDs.SRV_Age, passData.ageHandle);
                    cmdEncoder.SetComputeTextureParam(shader, upsample, PassShaderIDs.UAV_Output, passData.outputHandle);
                    cmdEncoder.SetComputeTextureParam(shader, upsample, SSGIPassUtilityData.UAV_ConfidenceID, passData.outputConfidenceHandle);
                    cmdEncoder.DispatchCompute(shader, upsample, passData.upsampleGroups.x, passData.upsampleGroups.y, 1);
                    cmdEncoder.EndSample(SSGIPassUtilityData.SSGIUpsampleSampler);
                });
            }

            context.features.MarkProduced(EFrameFeature.SSGI);
        }

        // Depth and GBuffer inputs shared by every kernel that tests or reconstructs the surface.
        static void BindSSGISurface(in RGComputeEncoder cmdEncoder, ComputeShader shader, int kernel, in SSGIPassData passData)
        {
            cmdEncoder.SetComputeTextureParam(shader, kernel, PassShaderIDs.SRV_DepthTexture, passData.depthTextureHandle);
            cmdEncoder.SetComputeTextureParam(shader, kernel, PassShaderIDs.SRV_GBufferB, passData.gBufferBHandle);
        }
    }
}
