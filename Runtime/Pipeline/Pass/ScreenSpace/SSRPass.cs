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
    // GPU-RECORD: CBV_SSRParameters Shaders/Pass/ScreenSpace/Compute_ScreenSpaceReflection.compute
    [StructLayout(LayoutKind.Sequential)]
    internal struct SSRParameters
    {
        public Vector4 resolution;
        public Vector4 traceResolution;
        public uint traceScale;
        public uint frameIndex;
        public float maxRoughness;
        public float edgeFade;
        public float mirrorRoughness;
        public float linearRoughness;
        public float brdfBias;
        public uint hiZSteps;
        public uint linearSteps;
        public uint binarySteps;
        public uint traceFlags;
        public uint resolveSamples;
        public uint samples;
        public float resolveRadius;
        public float temporalWeight;
        public float temporalClampScale;
        public float historyValid;
        public int debugMode;
        public uint sampleStride;
        public uint adaptive;
        public uint rayBudget;
        public uint padding0;
        public uint padding1;
        public uint padding2;
    }

    // Stochastic SSR (Frostbite): classify -> trace (Hi-Z or linear, indirect per tile class) -> resolve with ray reuse
    // -> temporal -> optional spatial. Kernel contracts are documented at the top of Compute_ScreenSpaceReflection.
    internal static class SSRPassUtilityData
    {
        internal static readonly int CBV_SSRParametersID = Shader.PropertyToID("CBV_SSRParameters");
        internal static readonly int SRV_TileListID = Shader.PropertyToID("SRV_TileList");
        internal static readonly int UAV_TileListID = Shader.PropertyToID("UAV_TileList");
        internal static readonly ProfilingSampler SSRClassifySampler = new ProfilingSampler("SSR_Classify");
        internal static readonly ProfilingSampler SSRTraceSampler = new ProfilingSampler("SSR_Trace");
        internal static readonly ProfilingSampler SSRResolveSampler = new ProfilingSampler("SSR_Resolve");
        internal static readonly ProfilingSampler SSRTemporalSampler = new ProfilingSampler("SSR_Temporal");
        internal static readonly ProfilingSampler SSRBilateralSampler = new ProfilingSampler("SSR_Bilateral");
#if UNITY_EDITOR || DEVELOPMENT_BUILD
        internal static readonly ProfilingSampler SSRDebugSampler = new ProfilingSampler("SSR_Debug");
#endif
        // Tile classes; also the order of the argument triplets and of the tile list segments.
        internal const int ClassHiZ = 0;
        internal const int ClassLinear = 1;
        internal const int ClassSkip = 2;

        internal static readonly int RankingTileID = Shader.PropertyToID("_Ranking_Tile");
        internal static readonly int ScramblingTileID = Shader.PropertyToID("_Scrambled_Tile");
        internal static readonly int OwenScrambledSobolID = Shader.PropertyToID("_ScrambledOwen_Noise");
        internal static readonly int SRV_HiZFurthestTextureID = Shader.PropertyToID("SRV_HiZFurthestTexture");
        internal static readonly int SRV_GBufferAID = Shader.PropertyToID("SRV_GBufferA");
        internal static readonly int SRV_RayHitID = Shader.PropertyToID("SRV_RayHit");
        internal static readonly int SRV_ResolvedID = Shader.PropertyToID("SRV_Resolved");
        internal static readonly int SRV_HitDistanceID = Shader.PropertyToID("SRV_HitDistance");
        internal static readonly int SRV_TileClassID = Shader.PropertyToID("SRV_TileClass");
        internal static readonly int UAV_TileClassID = Shader.PropertyToID("UAV_TileClass");
        internal static readonly int UAV_SamplesID = Shader.PropertyToID("UAV_Samples");
        internal static readonly int SRV_SamplesID = Shader.PropertyToID("SRV_Samples");
        internal static readonly int UAV_RayCountID = Shader.PropertyToID("UAV_RayCount");
        internal static readonly int SRV_RayCountID = Shader.PropertyToID("SRV_RayCount");
        internal static readonly int UAV_RayOffsetID = Shader.PropertyToID("UAV_RayOffset");
        internal static readonly int SRV_RayOffsetID = Shader.PropertyToID("SRV_RayOffset");
        internal static readonly int UAV_ResolvedID = Shader.PropertyToID("UAV_Resolved");
        internal static readonly int UAV_ResolvedConfidenceID = Shader.PropertyToID("UAV_ResolvedConfidence");
        internal static readonly int SRV_ResolvedConfidenceID = Shader.PropertyToID("SRV_ResolvedConfidence");
        internal static readonly int UAV_TemporalConfidenceID = Shader.PropertyToID("UAV_TemporalConfidence");
        internal static readonly int SRV_TemporalConfidenceID = Shader.PropertyToID("SRV_TemporalConfidence");
        internal static readonly int UAV_OutputConfidenceID = Shader.PropertyToID("UAV_OutputConfidence");
        internal static readonly int SRV_HistoryRadianceConfidenceID = Shader.PropertyToID("SRV_HistoryRadianceConfidence");
        internal static readonly int SSR_SpatialStepID = Shader.PropertyToID("SSR_SpatialStep");
#if UNITY_EDITOR || DEVELOPMENT_BUILD
        internal static readonly int UAV_DebugID = Shader.PropertyToID("UAV_Debug");
#endif

        internal const string RayHitName = "SSRRayHit";
        internal const string ResolvedName = "SSRResolved";
        internal const string HitDistanceName = "SSRHitDistance";
        internal const string TemporalName = "SSRTemporal";
        internal const string AgeName = "SSRAge";
        internal const string OutputName = "SSRTexture";
        internal const string HistoryRadianceName = "HistorySSRRadiance";
        internal const string HistoryAgeName = "HistorySSRAge";

#if UNITY_EDITOR || DEVELOPMENT_BUILD
        internal const string DebugName = "SSRDebug";

        internal static bool IsDebugView(EDebugView view) =>
            view == EDebugView.SSRTileClass || view == EDebugView.SSRRayHit || view == EDebugView.SSRConfidence || view == EDebugView.SSRHistoryAge;
#endif

        internal static TextureDescriptor CreateDescriptor(int width, int height, string name, GraphicsFormat format, FilterMode filter, int divisor = 1)
        {
            TextureDescriptor descriptor = TextureDescriptor.Create2D(name, width, height, format, ETextureSizingDomain.Internal, divisor);
            descriptor.filterMode = filter;
            return descriptor;
        }
    }

    internal sealed class SSRPass
    {
        readonly RGBuilder m_RGBuilder;
        readonly InfinityRenderPipelineResources m_Resources;

        internal SSRPass(RGBuilder graph, InfinityRenderPipelineResources resources)
        {
            m_RGBuilder = graph;
            m_Resources = resources;
        }

        struct SSRPassData
        {
            public RGConstantsHandle parametersHandle;
            public int2 tileCount;
            public int clearArgsKernel;
            public int classifyKernel;
            public int traceKernel;
            public int resolveKernel;
            public int temporalKernel;
            public int bilateralKernel;
            public int2 resolveGroups;
            public ComputeShader ssrShader;
            public Texture2D rankingTile;
            public Texture2D scramblingTile;
            public Texture2D owenScrambledSobol;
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
            public RGTextureHandle historyAgeHandle;
            public RGTextureHandle historyVarianceHandle;
            public RGBufferHandle tileArgsHandle;
            public RGBufferHandle tileListHandle;
            public RGTextureHandle tileClassHandle;
            public RGTextureHandle rayHitHandle;
            public RGBufferHandle samplesHandle;
            public RGBufferHandle rayCountHandle;
            public RGBufferHandle rayOffsetHandle;
            public RGTextureHandle resolvedHandle;
            public RGTextureHandle resolvedConfidenceHandle;
            public RGTextureHandle temporalConfidenceHandle;
            public RGTextureHandle filteredConfidenceHandle;
            public RGTextureHandle historyConfidenceHandle;
            public RGTextureHandle hitDistanceHandle;
            public bool directResolve;
            public bool captureRayHit;
            public LocalKeyword directResolveKeyword;
            public LocalKeyword captureHitKeyword;
            public RGTextureHandle varianceHandle;
            public RGTextureHandle temporalHandle;
            public RGTextureHandle ageHandle;
            public RGTextureHandle outputHandle;
            public RGTextureHandle filteredHandle;
            public RGTextureHandle spatialScratchHandle;
            public RGTextureHandle spatialScratchConfidenceHandle;
            public RGTextureHandle spatialVarianceAHandle;
            public RGTextureHandle spatialVarianceBHandle;
            public int spatialPasses;
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            public RGTextureHandle debugHandle;
            public bool runDebug;
            public int debugKernel;
            public int2 debugGroups;
#endif
        }

        internal void ComputeScreenSpaceReflection(in ViewContext context)
        {
            if (!context.features.ShouldRecord(EFrameFeature.SSR))
            {
                return;
            }

            SSRSettings settings = context.volumes.screenSpaceReflection.Resolve();
            int width = context.dimensions.internalSize.x;
            int height = context.dimensions.internalSize.y;
            int2 resolution = new int2(width, height);
            int2 traceResolution = ScreenSpaceTraceUtility.TraceSize(resolution, settings.halfResolution);
            int workWidth = width, workHeight = height;
            const int divisor = 1;
            int2 tileCount = ScreenSpaceTraceUtility.TileCount(traceResolution);
            int maxTiles = tileCount.x * tileCount.y;
            // The debug kernel reads SSR_DebugMode only; a release build writes 0.
            int debugMode = 0;
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            debugMode = (int)context.debugView;
            bool runDebug = SSRPassUtilityData.IsDebugView(context.debugView);
#endif
            int spatialPasses = math.clamp(settings.spatialPasses, 0, 3);
            bool runSpatial = spatialPasses > 0;
            bool directResolve = !settings.halfResolution && math.max(1, settings.resolveSamples) <= 1;
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            RenderCaptureSession rayCapture = RenderCaptureService.current;
            bool captureRayHit = context.debugView == EDebugView.SSRRayHit
                || (rayCapture != null && rayCapture.CaptureThisFrame && rayCapture.request.Matches(context.camera) && rayCapture.Captures(ECaptureBuffer.SSRRayHit));
            RGTextureHandle rayHitHandle = captureRayHit
                ? m_RGBuilder.scoper.CreateAndRegisterTexture(InfinityShaderIDs.SSRRayHitBuffer,
                    SSRPassUtilityData.CreateDescriptor(traceResolution.x, traceResolution.y, SSRPassUtilityData.RayHitName, GraphicsFormat.R32G32B32A32_SFloat, FilterMode.Point, settings.halfResolution ? 2 : 1))
                : default;
#else
            bool captureRayHit = false;
            RGTextureHandle rayHitHandle = default;
#endif
            RGTextureHandle resolvedHandle = m_RGBuilder.scoper.CreateAndRegisterTexture(InfinityShaderIDs.SSRResolvedBuffer,
                ScreenSpaceRadiance.CreateDescriptor(workWidth, workHeight, SSRPassUtilityData.ResolvedName, divisor));
            RGTextureHandle resolvedConfidenceHandle = m_RGBuilder.scoper.CreateAndRegisterTexture(InfinityShaderIDs.SSRResolvedConfidenceBuffer,
                ScreenSpaceRadiance.CreateConfidenceDescriptor(workWidth, workHeight, "SSRResolvedConfidence", divisor));
            RGTextureHandle hitDistanceHandle = m_RGBuilder.scoper.CreateAndRegisterTexture(InfinityShaderIDs.SSRHitDistanceBuffer,
                SSRPassUtilityData.CreateDescriptor(workWidth, workHeight, "SSRHitDistance", GraphicsFormat.R16_SFloat, FilterMode.Point, divisor));
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            RGTextureHandle debugHandle = default;
            if (runDebug)
            {
                debugHandle = m_RGBuilder.scoper.CreateAndRegisterTexture(InfinityShaderIDs.SSRDebugBuffer,
                    SSRPassUtilityData.CreateDescriptor(width, height, SSRPassUtilityData.DebugName, EffectivePipelineConfiguration.SceneColorFormat, FilterMode.Point));
            }
#endif

            TextureDescriptor historyRadianceDsc = ScreenSpaceRadiance.CreateDescriptor(workWidth, workHeight, SSRPassUtilityData.HistoryRadianceName, divisor);
            TextureDescriptor historyConfidenceDsc = ScreenSpaceRadiance.CreateConfidenceDescriptor(workWidth, workHeight, "HistorySSRConfidence", divisor);
            TextureDescriptor historyAgeDsc = SSRPassUtilityData.CreateDescriptor(workWidth, workHeight, SSRPassUtilityData.HistoryAgeName, GraphicsFormat.R8_UNorm, FilterMode.Point, divisor);
            TextureDescriptor historyVarianceDsc = SSRPassUtilityData.CreateDescriptor(workWidth, workHeight, "HistorySSRVariance", GraphicsFormat.R16_SFloat, FilterMode.Bilinear, divisor);
            HistoryRead radianceRead = context.historyCache.Read(InfinityShaderIDs.HistorySSRRadianceBuffer, historyRadianceDsc, context.resetsHistory);
            HistoryRead confidenceRead = context.historyCache.Read(InfinityShaderIDs.HistorySSRConfidenceBuffer, historyConfidenceDsc, context.resetsHistory);
            HistoryRead ageRead = context.historyCache.Read(InfinityShaderIDs.HistorySSRAgeBuffer, historyAgeDsc, context.resetsHistory);
            HistoryRead varianceRead = context.historyCache.Read(InfinityShaderIDs.HistorySSRVarianceBuffer, historyVarianceDsc, context.resetsHistory);
            RGTextureHandle historyRadianceHandle = m_RGBuilder.ImportTexture(radianceRead.textureHandle);
            RGTextureHandle historyConfidenceHandle = m_RGBuilder.ImportTexture(confidenceRead.textureHandle);
            RGTextureHandle historyAgeHandle = m_RGBuilder.ImportTexture(ageRead.textureHandle);
            RGTextureHandle historyVarianceHandle = m_RGBuilder.ImportTexture(varianceRead.textureHandle);
            RGTextureHandle temporalHandle = m_RGBuilder.ImportTexture(context.historyCache.GetWriteTexture(InfinityShaderIDs.HistorySSRRadianceBuffer, historyRadianceDsc));
            RGTextureHandle temporalConfidenceHandle = m_RGBuilder.ImportTexture(context.historyCache.GetWriteTexture(InfinityShaderIDs.HistorySSRConfidenceBuffer, historyConfidenceDsc));
            RGTextureHandle ageHandle = m_RGBuilder.ImportTexture(context.historyCache.GetWriteTexture(InfinityShaderIDs.HistorySSRAgeBuffer, historyAgeDsc));
            RGTextureHandle varianceHandle = m_RGBuilder.ImportTexture(context.historyCache.GetWriteTexture(InfinityShaderIDs.HistorySSRVarianceBuffer, historyVarianceDsc));
            m_RGBuilder.scoper.RegisterTexture(InfinityShaderIDs.SSRTemporalBuffer, temporalHandle);
            m_RGBuilder.scoper.RegisterTexture(InfinityShaderIDs.SSRTemporalConfidenceBuffer, temporalConfidenceHandle);
            m_RGBuilder.scoper.RegisterTexture(InfinityShaderIDs.SSRAgeBuffer, ageHandle);
            m_RGBuilder.scoper.RegisterTexture(InfinityShaderIDs.SSRVarianceBuffer, varianceHandle);
            context.historyCache.MarkProduced(InfinityShaderIDs.HistorySSRRadianceBuffer);
            context.historyCache.MarkProduced(InfinityShaderIDs.HistorySSRConfidenceBuffer);
            context.historyCache.MarkProduced(InfinityShaderIDs.HistorySSRAgeBuffer);
            context.historyCache.MarkProduced(InfinityShaderIDs.HistorySSRVarianceBuffer);
            RGTextureHandle filteredHandle = temporalHandle;
            RGTextureHandle filteredConfidenceHandle = temporalConfidenceHandle;
            if (runSpatial)
            {
                filteredHandle = m_RGBuilder.scoper.CreateAndRegisterTexture(InfinityShaderIDs.SSRFilteredBuffer,
                    ScreenSpaceRadiance.CreateDescriptor(workWidth, workHeight, "SSRFiltered", divisor));
                filteredConfidenceHandle = m_RGBuilder.scoper.CreateAndRegisterTexture(InfinityShaderIDs.SSRFilteredConfidenceBuffer,
                    ScreenSpaceRadiance.CreateConfidenceDescriptor(workWidth, workHeight, "SSRFilteredConfidence", divisor));
            }
            else
            {
                m_RGBuilder.scoper.RegisterTexture(InfinityShaderIDs.SSRFilteredBuffer, filteredHandle);
                m_RGBuilder.scoper.RegisterTexture(InfinityShaderIDs.SSRFilteredConfidenceBuffer, filteredConfidenceHandle);
            }
            m_RGBuilder.scoper.RegisterTexture(InfinityShaderIDs.SSRBuffer, filteredHandle);
            m_RGBuilder.scoper.RegisterTexture(InfinityShaderIDs.SSRConfidenceBuffer, filteredConfidenceHandle);
            m_RGBuilder.scoper.RegisterTexture(InfinityShaderIDs.HistorySSRRadianceBuffer, historyRadianceHandle);
            m_RGBuilder.scoper.RegisterTexture(InfinityShaderIDs.HistorySSRAgeBuffer, historyAgeHandle);
            m_RGBuilder.scoper.RegisterTexture(InfinityShaderIDs.HistorySSRVarianceBuffer, historyVarianceHandle);
            ScreenSpaceCameraState ssState = context.state.GetScreenSpaceState();
            bool historyValid = ssState.acceptedSSR && ssState.historyDepthValid && ssState.historyGBufferBValid
                && radianceRead.valid && confidenceRead.valid && ageRead.valid && varianceRead.valid;
            RGTextureHandle historyDepthHandle = m_RGBuilder.scoper.QueryTexture(InfinityShaderIDs.HistoryDepthBuffer);
            RGTextureHandle historyGBufferBHandle = m_RGBuilder.scoper.QueryTexture(InfinityShaderIDs.HistoryGBufferB);

            InfinityRenderPipelineRuntimeTextures textures = m_Resources.textures;

            {
                RGComputePassHandle<SSRPassData> passHandle = m_RGBuilder.AddComputePass<SSRPassData>(ProfilingSampler.Get(CustomSamplerId.ComputeScreenSpaceReflection));
                ref SSRPassData passData = ref passHandle.GetPassData();
                passData.parametersHandle = passHandle.WriteConstants(new SSRParameters
                {
                    resolution = new Vector4(resolution.x, resolution.y, 1.0f / resolution.x, 1.0f / resolution.y),
                    traceResolution = new Vector4(traceResolution.x, traceResolution.y, 1.0f / traceResolution.x, 1.0f / traceResolution.y),
                    traceScale = (uint)(settings.halfResolution ? 2 : 1),
                    frameIndex = (uint)context.cameraUniform.rawFrameIndex,
                    maxRoughness = settings.maxRoughness,
                    edgeFade = settings.edgeFade,
                    mirrorRoughness = settings.mirrorRoughness,
                    linearRoughness = settings.linearRoughness,
                    brdfBias = settings.brdfBias,
                    hiZSteps = (uint)math.max(1, settings.hiZSteps),
                    linearSteps = (uint)math.max(1, settings.linearSteps),
                    binarySteps = (uint)math.max(0, settings.binarySteps),
                    traceFlags = (uint)((settings.traceBehind ? 1 : 0) | (settings.traceToward ? 2 : 0)),
                    resolveSamples = (uint)math.max(1, settings.resolveSamples),
                    samples = (uint)math.clamp(settings.samples, 1, 4),
                    resolveRadius = settings.resolveRadius,
                    temporalWeight = settings.temporalWeight,
                    temporalClampScale = settings.temporalClampScale,
                    historyValid = historyValid ? 1 : 0,
                    debugMode = debugMode,
                    sampleStride = (uint)math.clamp(settings.samples, 1, 4),
                    adaptive = settings.adaptiveSamples ? 1u : 0u,
                    rayBudget = (uint)((traceResolution.x * traceResolution.y * 3 + 1) / 2)
                });
                passData.tileCount = tileCount;
                passData.ssrShader = m_Resources.shaders.ssrShader;
                passData.clearArgsKernel = m_Resources.kernels.ssrClearArgs.index;
                passData.classifyKernel = m_Resources.kernels.ssrClassify.index;
                passData.traceKernel = m_Resources.kernels.ssrTrace.index;
                passData.resolveKernel = m_Resources.kernels.ssrResolve.index;
                passData.temporalKernel = m_Resources.kernels.ssrTemporal.index;
                passData.bilateralKernel = m_Resources.kernels.ssrBilateral.index;
                passData.resolveGroups = new int2(m_Resources.kernels.ssrResolve.GroupsX(width), m_Resources.kernels.ssrResolve.GroupsY(height));
                passData.rankingTile = textures.blueNoiseRankingTile;
                passData.scramblingTile = textures.blueNoiseScramblingTile;
                passData.owenScrambledSobol = textures.blueNoiseOwenScrambledSobol;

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
                passData.historyAgeHandle = passHandle.ReadTexture(historyAgeHandle);
                passData.historyVarianceHandle = passHandle.ReadTexture(historyVarianceHandle);

                passData.tileArgsHandle = passHandle.CreatePassLocalBuffer(new BufferDescriptor(3, sizeof(uint), GraphicsBuffer.Target.IndirectArguments | GraphicsBuffer.Target.Structured) { name = "SSRTileArgs" });
                passData.tileListHandle = passHandle.CreatePassLocalBuffer(new BufferDescriptor(maxTiles, sizeof(uint), GraphicsBuffer.Target.Structured) { name = "SSRTileList" });
                TextureDescriptor tileClassDescriptor = SSRPassUtilityData.CreateDescriptor(tileCount.x, tileCount.y, "SSRTileClass", GraphicsFormat.R32_UInt, FilterMode.Point, 8 * (settings.halfResolution ? 2 : 1));
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                RenderCaptureSession capture = RenderCaptureService.current;
                bool captureTileClass = capture != null && capture.CaptureThisFrame && capture.request.Matches(context.camera)
                    && capture.Captures(ECaptureBuffer.SSRTileClass);
                // A captured classification must outlive this pass for the graph-owned Transfer readback.
                passData.tileClassHandle = captureTileClass
                    ? passHandle.WriteTexture(m_RGBuilder.scoper.CreateAndRegisterTexture(PassShaderIDs.Capture_SSRTileClass, tileClassDescriptor))
                    : passHandle.CreatePassLocalTexture(tileClassDescriptor);
#else
                passData.tileClassHandle = passHandle.CreatePassLocalTexture(tileClassDescriptor);
#endif
                passData.directResolve = directResolve;
                passData.captureRayHit = captureRayHit;
                passData.directResolveKeyword = m_Resources.kernels.ssrDirectResolve;
                passData.captureHitKeyword = m_Resources.kernels.ssrCaptureHit;
                passData.rayHitHandle = captureRayHit ? passHandle.WriteTexture(rayHitHandle) : default;
                int tracePixels = traceResolution.x * traceResolution.y;
                int recordCount = settings.adaptiveSamples
                    ? (tracePixels * 3 + 1) / 2
                    : tracePixels * math.clamp(settings.samples, 1, 4);
                passData.samplesHandle = directResolve
                    ? default
                    : passHandle.CreatePassLocalBuffer(new BufferDescriptor(math.max(1, recordCount), 16, GraphicsBuffer.Target.Structured) { name = "SSRSamples" });
                passData.rayCountHandle = passHandle.CreatePassLocalBuffer(new BufferDescriptor(math.max(1, tracePixels), sizeof(uint), GraphicsBuffer.Target.Structured) { name = "SSRRayCount" });
                passData.rayOffsetHandle = passHandle.CreatePassLocalBuffer(new BufferDescriptor(math.max(1, tracePixels), sizeof(uint), GraphicsBuffer.Target.Structured) { name = "SSRRayOffset" });
                passData.resolvedHandle = passHandle.WriteTexture(resolvedHandle);
                passData.resolvedConfidenceHandle = passHandle.WriteTexture(resolvedConfidenceHandle);
                passData.temporalConfidenceHandle = passHandle.WriteTexture(temporalConfidenceHandle);
                passData.filteredConfidenceHandle = runSpatial ? passHandle.WriteTexture(filteredConfidenceHandle) : passData.temporalConfidenceHandle;
                passData.historyConfidenceHandle = passHandle.ReadTexture(historyConfidenceHandle);
                passData.hitDistanceHandle = passHandle.WriteTexture(hitDistanceHandle);
                passData.varianceHandle = passHandle.WriteTexture(varianceHandle);
                passData.temporalHandle = passHandle.WriteTexture(temporalHandle);
                passData.ageHandle = passHandle.WriteTexture(ageHandle);
                passData.spatialPasses = spatialPasses;
                passData.filteredHandle = runSpatial ? passHandle.WriteTexture(filteredHandle) : passData.temporalHandle;
                passData.spatialVarianceAHandle = runSpatial
                    ? passHandle.CreatePassLocalTexture(SSRPassUtilityData.CreateDescriptor(workWidth, workHeight, "SSRVarianceScratchA", GraphicsFormat.R16_SFloat, FilterMode.Point, divisor))
                    : default;
                bool multiSpatial = spatialPasses > 1;
                passData.spatialScratchHandle = multiSpatial
                    ? passHandle.CreatePassLocalTexture(ScreenSpaceRadiance.CreateDescriptor(workWidth, workHeight, "SSRFilteredScratch", divisor))
                    : default;
                passData.spatialScratchConfidenceHandle = multiSpatial
                    ? passHandle.CreatePassLocalTexture(ScreenSpaceRadiance.CreateConfidenceDescriptor(workWidth, workHeight, "SSRFilteredScratchConfidence", divisor))
                    : default;
                passData.spatialVarianceBHandle = multiSpatial
                    ? passHandle.CreatePassLocalTexture(SSRPassUtilityData.CreateDescriptor(workWidth, workHeight, "SSRVarianceScratchB", GraphicsFormat.R16_SFloat, FilterMode.Point, divisor))
                    : default;
                passData.outputHandle = passData.filteredHandle;
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                passData.runDebug = runDebug;
                passData.debugHandle = runDebug ? passHandle.WriteTexture(debugHandle) : default;
                passData.debugKernel = m_Resources.kernels.ssrDebug.index;
                passData.debugGroups = new int2(m_Resources.kernels.ssrDebug.GroupsX(width), m_Resources.kernels.ssrDebug.GroupsY(height));
#endif

                passHandle.EnablePassCulling(false);
                passHandle.EnableAsyncCompute(true);
                passHandle.SetExecuteFunc((in SSRPassData passData, in RGComputeEncoder cmdEncoder) =>
                {
                    ComputeShader shader = passData.ssrShader;
                    int2 tileCount = passData.tileCount;
                    cmdEncoder.SetKeyword(shader, passData.directResolveKeyword, passData.directResolve);
                    cmdEncoder.SetKeyword(shader, passData.captureHitKeyword, passData.captureRayHit);
                    cmdEncoder.SetComputeConstantBufferParam(shader, SSRPassUtilityData.CBV_SSRParametersID, passData.parametersHandle);

                    cmdEncoder.BeginSample(SSRPassUtilityData.SSRClassifySampler);
                    int clearArgs = passData.clearArgsKernel;
                    cmdEncoder.SetComputeBufferParam(shader, clearArgs, PassShaderIDs.UAV_TileArgs, passData.tileArgsHandle);
                    cmdEncoder.DispatchCompute(shader, clearArgs, 1, 1, 1);
                    int classify = passData.classifyKernel;
                    BindSSRSurface(cmdEncoder, shader, classify, passData);
                    cmdEncoder.SetComputeBufferParam(shader, classify, PassShaderIDs.UAV_TileArgs, passData.tileArgsHandle);
                    cmdEncoder.SetComputeBufferParam(shader, classify, SSRPassUtilityData.UAV_TileListID, passData.tileListHandle);
                    cmdEncoder.SetComputeTextureParam(shader, classify, SSRPassUtilityData.UAV_TileClassID, passData.tileClassHandle);
                    if (passData.captureRayHit)
                    {
                        cmdEncoder.SetComputeTextureParam(shader, classify, PassShaderIDs.UAV_RayHit, passData.rayHitHandle);
                    }
                    cmdEncoder.SetComputeBufferParam(shader, classify, SSRPassUtilityData.UAV_RayCountID, passData.rayCountHandle);
                    cmdEncoder.SetComputeBufferParam(shader, classify, SSRPassUtilityData.UAV_RayOffsetID, passData.rayOffsetHandle);
                    cmdEncoder.SetComputeTextureParam(shader, classify, PassShaderIDs.SRV_HistoryVariance, passData.historyVarianceHandle);
                    cmdEncoder.DispatchCompute(shader, classify, tileCount.x, tileCount.y, 1);
                    cmdEncoder.EndSample(SSRPassUtilityData.SSRClassifySampler);

                    cmdEncoder.BeginSample(SSRPassUtilityData.SSRTraceSampler);
                    RecordSSRTrace(cmdEncoder, shader, passData.traceKernel, passData);
                    cmdEncoder.EndSample(SSRPassUtilityData.SSRTraceSampler);

                    int groupsX = passData.resolveGroups.x;
                    int groupsY = passData.resolveGroups.y;

                    if (!passData.directResolve)
                    {
                        cmdEncoder.BeginSample(SSRPassUtilityData.SSRResolveSampler);
                        int resolve = passData.resolveKernel;
                        BindSSRSurface(cmdEncoder, shader, resolve, passData);
                        cmdEncoder.SetComputeBufferParam(shader, resolve, SSRPassUtilityData.SRV_SamplesID, passData.samplesHandle);
                        cmdEncoder.SetComputeBufferParam(shader, resolve, SSRPassUtilityData.SRV_RayCountID, passData.rayCountHandle);
                        cmdEncoder.SetComputeBufferParam(shader, resolve, SSRPassUtilityData.SRV_RayOffsetID, passData.rayOffsetHandle);
                        cmdEncoder.SetComputeTextureParam(shader, resolve, SSRPassUtilityData.UAV_ResolvedID, passData.resolvedHandle);
                        cmdEncoder.SetComputeTextureParam(shader, resolve, SSRPassUtilityData.UAV_ResolvedConfidenceID, passData.resolvedConfidenceHandle);
                        cmdEncoder.SetComputeTextureParam(shader, resolve, PassShaderIDs.UAV_HitDistance, passData.hitDistanceHandle);
                        cmdEncoder.DispatchCompute(shader, resolve, groupsX, groupsY, 1);
                        cmdEncoder.EndSample(SSRPassUtilityData.SSRResolveSampler);
                    }

                    // Temporal
                    cmdEncoder.BeginSample(SSRPassUtilityData.SSRTemporalSampler);
                    int temporalKernel = passData.temporalKernel;
                    BindSSRSurface(cmdEncoder, shader, temporalKernel, passData);
                    cmdEncoder.SetComputeTextureParam(shader, temporalKernel, SSRPassUtilityData.SRV_ResolvedID, passData.resolvedHandle);
                    cmdEncoder.SetComputeTextureParam(shader, temporalKernel, SSRPassUtilityData.SRV_ResolvedConfidenceID, passData.resolvedConfidenceHandle);
                    cmdEncoder.SetComputeTextureParam(shader, temporalKernel, SSRPassUtilityData.SRV_HitDistanceID, passData.hitDistanceHandle);
                    cmdEncoder.SetComputeTextureParam(shader, temporalKernel, PassShaderIDs.SRV_HistoryVariance, passData.historyVarianceHandle);
                    cmdEncoder.SetComputeTextureParam(shader, temporalKernel, PassShaderIDs.UAV_Variance, passData.varianceHandle);
                    cmdEncoder.SetComputeTextureParam(shader, temporalKernel, PassShaderIDs.SRV_MotionTexture, passData.motionTextureHandle);
                    cmdEncoder.SetComputeTextureParam(shader, temporalKernel, PassShaderIDs.SRV_HistoryDepthTexture, passData.historyDepthHandle);
                    cmdEncoder.SetComputeTextureParam(shader, temporalKernel, PassShaderIDs.SRV_HistoryGBufferTextureB, passData.historyGBufferBHandle);
                    cmdEncoder.SetComputeTextureParam(shader, temporalKernel, PassShaderIDs.SRV_HistoryRadiance, passData.historyRadianceHandle);
                    cmdEncoder.SetComputeTextureParam(shader, temporalKernel, SSRPassUtilityData.SRV_HistoryRadianceConfidenceID, passData.historyConfidenceHandle);
                    cmdEncoder.SetComputeTextureParam(shader, temporalKernel, PassShaderIDs.SRV_HistoryAge, passData.historyAgeHandle);
                    cmdEncoder.SetComputeTextureParam(shader, temporalKernel, PassShaderIDs.UAV_Temporal, passData.temporalHandle);
                    cmdEncoder.SetComputeTextureParam(shader, temporalKernel, SSRPassUtilityData.UAV_TemporalConfidenceID, passData.temporalConfidenceHandle);
                    cmdEncoder.SetComputeTextureParam(shader, temporalKernel, PassShaderIDs.UAV_Age, passData.ageHandle);
                    cmdEncoder.DispatchCompute(shader, temporalKernel, groupsX, groupsY, 1);
                    cmdEncoder.EndSample(SSRPassUtilityData.SSRTemporalSampler);

                    if (passData.spatialPasses > 0)
                    {
                        cmdEncoder.BeginSample(SSRPassUtilityData.SSRBilateralSampler);
                        int bilateral = passData.bilateralKernel;
                        BindSSRSurface(cmdEncoder, shader, bilateral, passData);
                        for (int pass = 0; pass < passData.spatialPasses; ++pass)
                        {
                            int remaining = passData.spatialPasses - 1 - pass;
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

                            cmdEncoder.SetComputeIntParam(shader, SSRPassUtilityData.SSR_SpatialStepID, 1 << pass);
                            cmdEncoder.SetComputeTextureParam(shader, bilateral, PassShaderIDs.SRV_Temporal, inputColorHandle);
                            cmdEncoder.SetComputeTextureParam(shader, bilateral, SSRPassUtilityData.SRV_TemporalConfidenceID, inputConfidenceHandle);
                            cmdEncoder.SetComputeTextureParam(shader, bilateral, PassShaderIDs.SRV_Variance, inputVarianceHandle);
                            cmdEncoder.SetComputeTextureParam(shader, bilateral, PassShaderIDs.UAV_Output, outputColorHandle);
                            cmdEncoder.SetComputeTextureParam(shader, bilateral, SSRPassUtilityData.UAV_OutputConfidenceID, outputConfidenceHandle);
                            cmdEncoder.SetComputeTextureParam(shader, bilateral, PassShaderIDs.UAV_Variance, outputVarianceHandle);
                            cmdEncoder.DispatchCompute(shader, bilateral, groupsX, groupsY, 1);
                        }
                        cmdEncoder.EndSample(SSRPassUtilityData.SSRBilateralSampler);
                    }
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                    if (passData.runDebug)
                    {
                        cmdEncoder.BeginSample(SSRPassUtilityData.SSRDebugSampler);
                        int debugKernel = passData.debugKernel;
                        cmdEncoder.SetComputeTextureParam(shader, debugKernel, SSRPassUtilityData.SRV_TileClassID, passData.tileClassHandle);
                        if (passData.captureRayHit)
                        {
                            cmdEncoder.SetComputeTextureParam(shader, debugKernel, SSRPassUtilityData.SRV_RayHitID, passData.rayHitHandle);
                        }
                        cmdEncoder.SetComputeTextureParam(shader, debugKernel, SSRPassUtilityData.SRV_ResolvedID, passData.resolvedHandle);
                        cmdEncoder.SetComputeTextureParam(shader, debugKernel, PassShaderIDs.SRV_Age, passData.ageHandle);
                        cmdEncoder.SetComputeTextureParam(shader, debugKernel, SSRPassUtilityData.UAV_DebugID, passData.debugHandle);
                        cmdEncoder.DispatchCompute(shader, debugKernel, passData.debugGroups.x, passData.debugGroups.y, 1);
                        cmdEncoder.EndSample(SSRPassUtilityData.SSRDebugSampler);
                    }
#endif
                });
            }

            context.features.MarkProduced(EFrameFeature.SSR);
        }

        // Depth and GBuffer inputs shared by every kernel that tests or reconstructs the surface.
        static void BindSSRSurface(in RGComputeEncoder cmdEncoder, ComputeShader shader, int kernel, in SSRPassData passData)
        {
            cmdEncoder.SetComputeTextureParam(shader, kernel, PassShaderIDs.SRV_DepthTexture, passData.depthTextureHandle);
            cmdEncoder.SetComputeTextureParam(shader, kernel, SSRPassUtilityData.SRV_GBufferAID, passData.gBufferAHandle);
            cmdEncoder.SetComputeTextureParam(shader, kernel, PassShaderIDs.SRV_GBufferB, passData.gBufferBHandle);
        }

        static void RecordSSRTrace(in RGComputeEncoder cmdEncoder, ComputeShader shader, int kernel, in SSRPassData passData)
        {
            BindSSRSurface(cmdEncoder, shader, kernel, passData);
            cmdEncoder.SetComputeBufferParam(shader, kernel, SSRPassUtilityData.SRV_TileListID, passData.tileListHandle);
            cmdEncoder.SetComputeTextureParam(shader, kernel, SSRPassUtilityData.SRV_TileClassID, passData.tileClassHandle);
            cmdEncoder.SetComputeTextureParam(shader, kernel, PassShaderIDs.SRV_HiZClosestTexture, passData.hiZTextureHandle);
            cmdEncoder.SetComputeTextureParam(shader, kernel, SSRPassUtilityData.SRV_HiZFurthestTextureID, passData.hiZFurthestTextureHandle);
            cmdEncoder.SetComputeTextureParam(shader, kernel, SSRPassUtilityData.RankingTileID, passData.rankingTile, TextureView.Whole(passData.rankingTile));
            cmdEncoder.SetComputeTextureParam(shader, kernel, SSRPassUtilityData.ScramblingTileID, passData.scramblingTile, TextureView.Whole(passData.scramblingTile));
            cmdEncoder.SetComputeTextureParam(shader, kernel, SSRPassUtilityData.OwenScrambledSobolID, passData.owenScrambledSobol, TextureView.Whole(passData.owenScrambledSobol));
            if (passData.captureRayHit)
            {
                cmdEncoder.SetComputeTextureParam(shader, kernel, PassShaderIDs.UAV_RayHit, passData.rayHitHandle);
            }
            if (passData.directResolve)
            {
                cmdEncoder.SetComputeTextureParam(shader, kernel, SSRPassUtilityData.UAV_ResolvedID, passData.resolvedHandle);
                cmdEncoder.SetComputeTextureParam(shader, kernel, SSRPassUtilityData.UAV_ResolvedConfidenceID, passData.resolvedConfidenceHandle);
                cmdEncoder.SetComputeTextureParam(shader, kernel, PassShaderIDs.UAV_HitDistance, passData.hitDistanceHandle);
            }
            else
            {
                cmdEncoder.SetComputeBufferParam(shader, kernel, SSRPassUtilityData.UAV_SamplesID, passData.samplesHandle);
            }
            cmdEncoder.SetComputeBufferParam(shader, kernel, SSRPassUtilityData.SRV_RayCountID, passData.rayCountHandle);
            cmdEncoder.SetComputeBufferParam(shader, kernel, SSRPassUtilityData.SRV_RayOffsetID, passData.rayOffsetHandle);
            TemporalColorSourcePass.BindTemporalColorView(cmdEncoder, shader, kernel, passData.temporalColor);
            cmdEncoder.SetComputeTextureParam(shader, kernel, PassShaderIDs.SRV_MotionTexture, passData.motionTextureHandle);
            if (passData.directResolve)
            {
                cmdEncoder.DispatchCompute(shader, kernel, passData.tileCount.x, passData.tileCount.y, 1);
            }
            else
            {
                cmdEncoder.DispatchComputeIndirect(shader, kernel, passData.tileArgsHandle, 0);
            }
        }
    }
}
