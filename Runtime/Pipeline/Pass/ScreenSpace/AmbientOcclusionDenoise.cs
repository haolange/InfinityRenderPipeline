using System.Runtime.InteropServices;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using InfinityTech.Core;
using InfinityTech.Rendering.GPUResource;
using InfinityTech.Rendering.RenderGraph;
using InfinityTech.Rendering.Volume;

namespace InfinityTech.Rendering.Pipeline
{
    // GPU-RECORD: CBV_OcclusionParameters Shaders/Pass/ScreenSpace/Common.hlsl
    [StructLayout(LayoutKind.Sequential)]
    internal struct OcclusionParameters
    {
        public int numRays;
        public int numSteps;
        public float power;
        public float radius;
        public float intensity;
        public float sharpness;
        public float halfProjScale;
        public float temporalOffset;
        public float temporalDirection;
        public float temporalScale;
        public float temporalWeight;
        public int historyValid;
        public Vector4 resolution;
        public Vector4 upsampleSize;
        public uint frameIndex;
        public uint padding0;
        public uint padding1;
        public uint padding2;
    }

    internal static class AmbientOcclusionDenoiseUtilityData
    {
        internal static readonly int CBV_OcclusionParametersID = Shader.PropertyToID("CBV_OcclusionParameters");
        internal static readonly int AO_SpatialStepID = Shader.PropertyToID("AO_SpatialStep");
        internal static readonly int SRV_HalfResDepthTextureID = Shader.PropertyToID("SRV_HalfResDepthTexture");
        internal static readonly int SRV_HalfResNormalTextureID = Shader.PropertyToID("SRV_HalfResNormalTexture");
        internal static readonly int SRV_HistoryHitDistanceID = Shader.PropertyToID("SRV_HistoryHitDistance");
        internal static readonly int SRV_HistoryTextureID = Shader.PropertyToID("SRV_HistoryTexture");
        internal static readonly int UAV_SpatialTextureID = Shader.PropertyToID("UAV_SpatialTexture");
        internal static readonly int PendingHistoryID = Shader.PropertyToID("UAV_OcclusionHistoryTexture");
        internal static readonly int UAV_UpsampleTextureID = Shader.PropertyToID("UAV_UpsampleTexture");

        internal static readonly string OcclusionTextureName = "OcclusionTexture";
        internal static readonly string OcclusionTraceTextureName = "OcclusionHalfTexture";
        internal static readonly string SpatialTempTextureName = "SpatialTempTexture";
        internal static readonly string HistoryOcclusionTextureName = "HistoryOcclusionTexture";
        internal static readonly string HitDistanceTextureName = "RTAOHitDistanceTexture";

        internal static readonly ProfilingSampler AOSpatialXSampler = new ProfilingSampler("SpatialX");
        internal static readonly ProfilingSampler AOSpatialYSampler = new ProfilingSampler("SpatialY");
        internal static readonly ProfilingSampler AOSpatialAtrousSampler = new ProfilingSampler("SpatialAtrous");
        internal static readonly ProfilingSampler AOTemporalSampler = new ProfilingSampler("Temporal");
        internal static readonly ProfilingSampler AOUpsampleSampler = new ProfilingSampler("Upsample");
        internal static readonly ProfilingSampler AOFinalizeSampler = new ProfilingSampler("Finalize");
    }

    internal struct AmbientOcclusionDenoiseTargets
    {
        public int fullWidth;
        public int fullHeight;
        public int traceWidth;
        public int traceHeight;
        public bool fullRes;
        public bool useTemporal;
        public bool useHitDistance;
        public int historyValid;
        public RGTextureHandle traceDepthTextureHandle;
        public RGTextureHandle traceNormalTextureHandle;
        public RGTextureHandle gBufferAHandle;
        public RGTextureHandle historyDistanceHandle;
        public RGTextureHandle pendingDistanceHandle;
        public RGTextureHandle fullResDepthTextureHandle;
        public RGTextureHandle fullResNormalTextureHandle;
        public RGTextureHandle halfResDepthTextureHandle;
        public RGTextureHandle halfResNormalTextureHandle;
        public RGTextureHandle motionTextureHandle;
        public RGTextureHandle historyDepthTextureHandle;
        public RGTextureHandle historyNormalTextureHandle;
        public RGTextureHandle traceOcclusionHandle;
        public RGTextureHandle hitDistanceHandle;
        public RGTextureHandle spatialTempHandle;
        public RGTextureHandle historyOcclusionHandle;
        public RGTextureHandle pendingOcclusionHandle;
        public RGTextureHandle outputOcclusionHandle;
    }

    internal struct AmbientOcclusionDenoiseDispatchData
    {
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
        public RenderCapturePass.CaptureStageSnapshot traceSnapshot;
        public RenderCapturePass.CaptureStageSnapshot spatialXSnapshot;
        public RenderCapturePass.CaptureStageSnapshot spatialYSnapshot;
        public RenderCapturePass.CaptureStageSnapshot temporalSnapshot;
#endif
        public RGConstantsHandle parametersHandle;
        public ComputeShader ssaoShader;
        public int spatialXKernel;
        public int spatialYKernel;
        public int spatialAtrousHistoryKernel;
        public int spatialAtrousKernel;
        public int temporalKernel;
        public int upsampleKernel;
        public int finalizeKernel;
        public int2 traceGroups;
        public int2 fullGroups;
        public bool fullRes;
        public bool useTemporal;
        public bool useHitDistance;
        public LocalKeyword fullResKeyword;
        public LocalKeyword hitDistanceKeyword;
        public RGTextureHandle traceDepthTextureHandle;
        public RGTextureHandle traceNormalTextureHandle;
        public RGTextureHandle gBufferAHandle;
        public RGTextureHandle historyDistanceHandle;
        public RGTextureHandle pendingDistanceHandle;
        public RGTextureHandle fullResDepthTextureHandle;
        public RGTextureHandle fullResNormalTextureHandle;
        public RGTextureHandle halfResDepthTextureHandle;
        public RGTextureHandle halfResNormalTextureHandle;
        public RGTextureHandle motionTextureHandle;
        public RGTextureHandle historyDepthTextureHandle;
        public RGTextureHandle historyNormalTextureHandle;
        public RGTextureHandle traceOcclusionHandle;
        public RGTextureHandle hitDistanceHandle;
        public RGTextureHandle spatialTempHandle;
        public RGTextureHandle temporalDistanceHandle;
        public RGTextureHandle historyOcclusionHandle;
        public RGTextureHandle pendingOcclusionHandle;
        public RGTextureHandle outputOcclusionHandle;
    }

    internal static class AmbientOcclusionDenoise
    {
        private static TextureDescriptor CreateTraceDescriptor(int width, int height, string name, GraphicsFormat format, int divisor)
        {
            return TextureDescriptor.Create2D(name, width, height, format, ETextureSizingDomain.Internal, divisor);
        }

        internal static AmbientOcclusionDenoiseTargets PrepareTargets(
            RGBuilder graph,
            in ViewContext context,
            EFrameFeature producer,
            bool fullRes,
            float temporalWeight,
            bool allocateHitDistance = false)
        {
            var targets = new AmbientOcclusionDenoiseTargets();
            ScreenSpaceCameraState ssState = context.state.GetScreenSpaceState();
            ssState.aoFullResThisFrame = fullRes;

            int fullWidth = context.dimensions.internalSize.x;
            int fullHeight = context.dimensions.internalSize.y;
            int divisor = fullRes ? 1 : 2;
            int traceWidth = fullRes ? fullWidth : Mathf.Max(1, fullWidth >> 1);
            int traceHeight = fullRes ? fullHeight : Mathf.Max(1, fullHeight >> 1);

            TextureDescriptor occlusionDsc = new TextureDescriptor(fullWidth, fullHeight, ETextureSizingDomain.Internal)
            {
                name = AmbientOcclusionDenoiseUtilityData.OcclusionTextureName,
                dimension = TextureDimension.Tex2D,
                colorFormat = GraphicsFormat.R8G8_UNorm,
                enableRandomWrite = true,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };
            targets.outputOcclusionHandle = graph.scoper.CreateAndRegisterTexture(InfinityShaderIDs.OcclusionBuffer, occlusionDsc);

            TextureDescriptor traceOcclusionDsc = CreateTraceDescriptor(traceWidth, traceHeight,
                AmbientOcclusionDenoiseUtilityData.OcclusionTraceTextureName, GraphicsFormat.R8G8_UNorm, divisor);
            targets.traceOcclusionHandle = graph.scoper.CreateAndRegisterTexture(InfinityShaderIDs.OcclusionHalfBuffer, traceOcclusionDsc);

            TextureDescriptor spatialTempDsc = CreateTraceDescriptor(traceWidth, traceHeight,
                AmbientOcclusionDenoiseUtilityData.SpatialTempTextureName, GraphicsFormat.R8G8_UNorm, divisor);
            targets.spatialTempHandle = graph.scoper.CreateAndRegisterTexture(InfinityShaderIDs.SpatialTempBuffer, spatialTempDsc);

            targets.useHitDistance = allocateHitDistance;
            if (allocateHitDistance)
            {
                TextureDescriptor hitDistanceDsc = CreateTraceDescriptor(traceWidth, traceHeight,
                    AmbientOcclusionDenoiseUtilityData.HitDistanceTextureName, GraphicsFormat.R8_UNorm, divisor);
                hitDistanceDsc.filterMode = FilterMode.Point;
                targets.hitDistanceHandle = graph.scoper.CreateAndRegisterTexture(InfinityShaderIDs.RTAOHitDistanceBuffer, hitDistanceDsc);
            }

            bool useTemporal = temporalWeight > 0f && context.policy.temporal && context.features.ShouldRecord(EFrameFeature.HiZ) && context.features.ShouldRecord(EFrameFeature.Motion);
            int historyValid = 0;
            if (useTemporal)
            {
                bool distanceValid = true;
                TextureDescriptor historyAODsc = CreateTraceDescriptor(traceWidth, traceHeight,
                    AmbientOcclusionDenoiseUtilityData.HistoryOcclusionTextureName, GraphicsFormat.R8G8_UNorm, divisor);
                historyAODsc.filterMode = FilterMode.Bilinear;
                HistoryRead occlusionRead = context.historyCache.Read(InfinityShaderIDs.HistoryOcclusionBuffer, historyAODsc, context.resetsHistory);
                targets.historyOcclusionHandle = graph.ImportTexture(occlusionRead.textureHandle);
                graph.scoper.RegisterTexture(InfinityShaderIDs.HistoryOcclusionBuffer, targets.historyOcclusionHandle);
                targets.pendingOcclusionHandle = graph.ImportTexture(context.historyCache.GetWriteTexture(InfinityShaderIDs.HistoryOcclusionBuffer, historyAODsc));
                context.historyCache.MarkProduced(InfinityShaderIDs.HistoryOcclusionBuffer);
                if (allocateHitDistance)
                {
                    TextureDescriptor distanceDescriptor = historyAODsc;
                    distanceDescriptor.name = "HistoryRTAOHitDistance";
                    distanceDescriptor.colorFormat = GraphicsFormat.R8_UNorm;
                    RGResourceKey key = InfinityShaderIDs.HistoryRTAOHitDistanceBuffer;
                    HistoryRead distanceRead = context.historyCache.Read(key, distanceDescriptor, context.resetsHistory);
                    targets.historyDistanceHandle = graph.ImportTexture(distanceRead.textureHandle);
                    targets.pendingDistanceHandle = graph.ImportTexture(context.historyCache.GetWriteTexture(key, distanceDescriptor));
                    context.historyCache.MarkProduced(key);
                    distanceValid = distanceRead.valid;
                }
                ssState.temporalHistoryThisFrame = true;

                bool sameProducerAndScale = ssState.acceptedAOProducer == producer && ssState.acceptedAOFullRes == fullRes;
                historyValid = ssState.acceptedGTAOTemporal && sameProducerAndScale
                    && ssState.historyDepthValid && ssState.historyGBufferBValid
                    && distanceValid && occlusionRead.valid ? 1 : 0;

                targets.motionTextureHandle = graph.scoper.QueryTexture(InfinityShaderIDs.MotionBuffer);
                targets.historyDepthTextureHandle = graph.scoper.QueryTexture(InfinityShaderIDs.HistoryDepthBuffer);
                targets.historyNormalTextureHandle = graph.scoper.QueryTexture(InfinityShaderIDs.HistoryGBufferB);
            }

            targets.fullResDepthTextureHandle = graph.scoper.QueryTexture(InfinityShaderIDs.DepthBuffer);
            targets.gBufferAHandle = graph.scoper.QueryTexture(InfinityShaderIDs.GBufferA);
            targets.fullResNormalTextureHandle = graph.scoper.QueryTexture(InfinityShaderIDs.GBufferB);
            if (!fullRes)
            {
                targets.halfResDepthTextureHandle = graph.scoper.QueryTexture(InfinityShaderIDs.HalfResDepthBuffer);
                targets.halfResNormalTextureHandle = graph.scoper.QueryTexture(InfinityShaderIDs.HalfResNormalBuffer);
                targets.traceDepthTextureHandle = targets.halfResDepthTextureHandle;
                targets.traceNormalTextureHandle = targets.halfResNormalTextureHandle;
            }
            else
            {
                targets.traceDepthTextureHandle = targets.fullResDepthTextureHandle;
                targets.traceNormalTextureHandle = targets.fullResNormalTextureHandle;
            }

            targets.fullWidth = fullWidth;
            targets.fullHeight = fullHeight;
            targets.traceWidth = traceWidth;
            targets.traceHeight = traceHeight;
            targets.fullRes = fullRes;
            targets.useTemporal = useTemporal;
            targets.historyValid = historyValid;
            return targets;
        }

        internal static AmbientOcclusionDenoiseDispatchData BindPassResources<TPassData>(
            in RGComputePassHandle<TPassData> passHandle,
            InfinityRenderPipelineResources resources,
            in AmbientOcclusionDenoiseTargets targets,
            in OcclusionParameters parameters
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
            , RenderCapturePass renderCapturePass
#endif
            ) where TPassData : struct
        {
            var data = new AmbientOcclusionDenoiseDispatchData
            {
                parametersHandle = passHandle.WriteConstants(parameters),
                ssaoShader = resources.shaders.ssaoShader,
                spatialXKernel = resources.kernels.occlusionSpatialX.index,
                spatialYKernel = resources.kernels.occlusionSpatialY.index,
                spatialAtrousHistoryKernel = resources.kernels.occlusionSpatialAtrousHistory.index,
                spatialAtrousKernel = resources.kernels.occlusionSpatialAtrous.index,
                temporalKernel = resources.kernels.occlusionTemporal.index,
                upsampleKernel = resources.kernels.occlusionUpsample.index,
                finalizeKernel = resources.kernels.occlusionFinalize.index,
                traceGroups = new int2(resources.kernels.occlusionSpatialX.GroupsX(targets.traceWidth), resources.kernels.occlusionSpatialX.GroupsY(targets.traceHeight)),
                fullGroups = new int2(resources.kernels.occlusionUpsample.GroupsX(targets.fullWidth), resources.kernels.occlusionUpsample.GroupsY(targets.fullHeight)),
                fullRes = targets.fullRes,
                useTemporal = targets.useTemporal,
                useHitDistance = targets.useHitDistance,
                fullResKeyword = resources.kernels.occlusionFullRes,
                hitDistanceKeyword = resources.kernels.occlusionHitDistance,
                traceDepthTextureHandle = passHandle.ReadTexture(targets.traceDepthTextureHandle),
                gBufferAHandle = passHandle.ReadTexture(targets.gBufferAHandle),
                traceNormalTextureHandle = passHandle.ReadTexture(targets.traceNormalTextureHandle),
                fullResDepthTextureHandle = passHandle.ReadTexture(targets.fullResDepthTextureHandle),
                fullResNormalTextureHandle = passHandle.ReadTexture(targets.fullResNormalTextureHandle),
                halfResDepthTextureHandle = targets.fullRes ? default : passHandle.ReadTexture(targets.halfResDepthTextureHandle),
                halfResNormalTextureHandle = targets.fullRes ? default : passHandle.ReadTexture(targets.halfResNormalTextureHandle),
                motionTextureHandle = targets.useTemporal ? passHandle.ReadTexture(targets.motionTextureHandle) : default,
                historyDepthTextureHandle = targets.useTemporal ? passHandle.ReadTexture(targets.historyDepthTextureHandle) : default,
                historyNormalTextureHandle = targets.useTemporal ? passHandle.ReadTexture(targets.historyNormalTextureHandle) : default,
                traceOcclusionHandle = passHandle.WriteTexture(targets.traceOcclusionHandle),
                hitDistanceHandle = targets.useHitDistance ? passHandle.ReadTexture(targets.hitDistanceHandle) : default,
                spatialTempHandle = passHandle.WriteTexture(targets.spatialTempHandle),
                historyOcclusionHandle = targets.useTemporal ? passHandle.ReadTexture(targets.historyOcclusionHandle) : default,
                pendingOcclusionHandle = targets.useTemporal ? passHandle.WriteTexture(targets.pendingOcclusionHandle) : default,
                outputOcclusionHandle = passHandle.WriteTexture(targets.outputOcclusionHandle),
            };
            if (targets.useHitDistance && targets.useTemporal)
            {
                data.historyDistanceHandle = passHandle.ReadTexture(targets.historyDistanceHandle);
                data.pendingDistanceHandle = passHandle.WriteTexture(targets.pendingDistanceHandle);
                TextureDescriptor distanceDescriptor = CreateTraceDescriptor(targets.traceWidth, targets.traceHeight,
                    "TemporalRTAOHitDistance", GraphicsFormat.R8_UNorm, targets.fullRes ? 1 : 2);
                data.temporalDistanceHandle = passHandle.CreatePassLocalTexture(distanceDescriptor);
            }

#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
            if (renderCapturePass != null)
            {
                bool rtaoTemporal = targets.useHitDistance && targets.useTemporal;
                data.spatialXSnapshot = renderCapturePass.PrepareStageSnapshot(passHandle, ECaptureBuffer.AOSpatialX,
                    rtaoTemporal ? targets.pendingOcclusionHandle : targets.spatialTempHandle);
                data.spatialYSnapshot = renderCapturePass.PrepareStageSnapshot(passHandle, ECaptureBuffer.AOSpatialY,
                    targets.traceOcclusionHandle);
                data.temporalSnapshot = targets.useTemporal
                    ? renderCapturePass.PrepareStageSnapshot(passHandle, ECaptureBuffer.AOTemporal,
                        targets.useHitDistance ? data.spatialTempHandle : targets.pendingOcclusionHandle)
                    : default;
            }
#endif
            return data;
        }

        internal static void RecordStandalonePass(
            RGBuilder graph,
            InfinityRenderPipelineResources resources,
            in AmbientOcclusionDenoiseTargets targets,
            in OcclusionParameters parameters
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
            , RenderCapturePass renderCapturePass
#endif
            )
        {
            RGComputePassHandle<AmbientOcclusionDenoiseDispatchData> passHandle =
                graph.AddComputePass<AmbientOcclusionDenoiseDispatchData>(PipelineProfiles.Get(CustomSamplerId.ComputeAmbientOcclusionDenoise));
            ref AmbientOcclusionDenoiseDispatchData passData = ref passHandle.GetPassData();
            passData = BindPassResources(passHandle, resources, in targets, in parameters
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
                , renderCapturePass
#endif
                );
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
            if (renderCapturePass != null)
            {
                passData.traceSnapshot = renderCapturePass.PrepareStageSnapshot(passHandle, ECaptureBuffer.AOTrace, targets.traceOcclusionHandle);
            }
#endif
            passHandle.ReadTexture(targets.traceOcclusionHandle);
            passHandle.EnablePassCulling(false);
            passHandle.EnableAsyncCompute(true);
            passHandle.SetExecuteFunc((in AmbientOcclusionDenoiseDispatchData data, in RGComputeEncoder cmdEncoder) =>
            {
                cmdEncoder.SetKeyword(data.ssaoShader, data.fullResKeyword, data.fullRes);
                cmdEncoder.SetKeyword(data.ssaoShader, data.hitDistanceKeyword, data.useHitDistance);
                cmdEncoder.SetComputeConstantBufferParam(data.ssaoShader, AmbientOcclusionDenoiseUtilityData.CBV_OcclusionParametersID, data.parametersHandle);
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
                data.traceSnapshot.Record(cmdEncoder, data.traceOcclusionHandle);
#endif
                Dispatch(cmdEncoder, in data);
            });
        }

        private static void DispatchAtrousStep(
            in RGComputeEncoder cmdEncoder,
            ComputeShader shader,
            int kernel,
            in AmbientOcclusionDenoiseDispatchData data,
            uint step,
            RGTextureHandle occlusionInputHandle,
            RGTextureHandle hitDistanceHandle,
            RGTextureHandle outputHandle)
        {
            cmdEncoder.SetComputeIntParam(shader, AmbientOcclusionDenoiseUtilityData.AO_SpatialStepID, (int)step);
            cmdEncoder.SetComputeTextureParam(shader, kernel, PassShaderIDs.SRV_DepthTexture, data.traceDepthTextureHandle);
            cmdEncoder.SetComputeTextureParam(shader, kernel, PassShaderIDs.SRV_GBufferA, data.gBufferAHandle);
            cmdEncoder.SetComputeTextureParam(shader, kernel, PassShaderIDs.SRV_NormalTexture, data.traceNormalTextureHandle);
            cmdEncoder.SetComputeTextureParam(shader, kernel, PassShaderIDs.SRV_OcclusionTexture, occlusionInputHandle);
            cmdEncoder.SetComputeTextureParam(shader, kernel, PassShaderIDs.SRV_HitDistance, hitDistanceHandle);
            cmdEncoder.SetComputeTextureParam(shader, kernel, AmbientOcclusionDenoiseUtilityData.UAV_SpatialTextureID, outputHandle);
            cmdEncoder.DispatchCompute(shader, kernel, data.traceGroups.x, data.traceGroups.y, 1);
        }

        internal static void Dispatch(in RGComputeEncoder cmdEncoder, in AmbientOcclusionDenoiseDispatchData data)
        {
            ComputeShader shader = data.ssaoShader;
            int traceGroupsX = data.traceGroups.x;
            int traceGroupsY = data.traceGroups.y;
            int fullGroupsX = data.fullGroups.x;
            int fullGroupsY = data.fullGroups.y;

            // Temporal accumulation runs on raw trace AO before spatial filtering so stochastic variance is preserved.
            RGTextureHandle spatialSourceHandle = data.traceOcclusionHandle;
            if (data.useTemporal)
            {
                RGTextureHandle temporalOutputHandle = data.useHitDistance ? data.spatialTempHandle : data.pendingOcclusionHandle;
                int temporal = data.temporalKernel;
                using (cmdEncoder.Profile(AmbientOcclusionDenoiseUtilityData.AOTemporalSampler))
                {
                    cmdEncoder.SetComputeTextureParam(shader, temporal, PassShaderIDs.SRV_DepthTexture, data.traceDepthTextureHandle);
                    cmdEncoder.SetComputeTextureParam(shader, temporal, PassShaderIDs.SRV_GBufferA, data.gBufferAHandle);
                    cmdEncoder.SetComputeTextureParam(shader, temporal, PassShaderIDs.SRV_NormalTexture, data.traceNormalTextureHandle);
                    cmdEncoder.SetComputeTextureParam(shader, temporal, PassShaderIDs.SRV_OcclusionTexture, data.traceOcclusionHandle);
                    if (data.useHitDistance)
                    {
                        cmdEncoder.SetComputeTextureParam(shader, temporal, PassShaderIDs.SRV_HitDistance, data.hitDistanceHandle);
                        cmdEncoder.SetComputeTextureParam(shader, temporal, AmbientOcclusionDenoiseUtilityData.SRV_HistoryHitDistanceID, data.historyDistanceHandle);
                        cmdEncoder.SetComputeTextureParam(shader, temporal, PassShaderIDs.UAV_HitDistance, data.temporalDistanceHandle);
                    }
                    cmdEncoder.SetComputeTextureParam(shader, temporal, AmbientOcclusionDenoiseUtilityData.SRV_HistoryTextureID, data.historyOcclusionHandle);
                    cmdEncoder.SetComputeTextureParam(shader, temporal, PassShaderIDs.SRV_HistoryDepthTexture, data.historyDepthTextureHandle);
                    cmdEncoder.SetComputeTextureParam(shader, temporal, PassShaderIDs.SRV_HistoryGBufferTextureB, data.historyNormalTextureHandle);
                    cmdEncoder.SetComputeTextureParam(shader, temporal, PassShaderIDs.SRV_MotionTexture, data.motionTextureHandle);
                    cmdEncoder.SetComputeTextureParam(shader, temporal, AmbientOcclusionDenoiseUtilityData.PendingHistoryID, temporalOutputHandle);
                    cmdEncoder.DispatchCompute(shader, temporal, traceGroupsX, traceGroupsY, 1);
                }
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
                data.temporalSnapshot.Record(cmdEncoder, temporalOutputHandle);
#endif
                spatialSourceHandle = temporalOutputHandle;
            }

            if (data.useHitDistance)
            {
                using (cmdEncoder.Profile(AmbientOcclusionDenoiseUtilityData.AOSpatialAtrousSampler))
                {
                    if (data.useTemporal)
                    {
                        int atrousHistory = data.spatialAtrousHistoryKernel;
                        cmdEncoder.SetComputeTextureParam(shader, atrousHistory, PassShaderIDs.SRV_DepthTexture, data.traceDepthTextureHandle);
                        cmdEncoder.SetComputeTextureParam(shader, atrousHistory, PassShaderIDs.SRV_GBufferA, data.gBufferAHandle);
                        cmdEncoder.SetComputeTextureParam(shader, atrousHistory, PassShaderIDs.SRV_NormalTexture, data.traceNormalTextureHandle);
                        cmdEncoder.SetComputeTextureParam(shader, atrousHistory, PassShaderIDs.SRV_OcclusionTexture, data.spatialTempHandle);
                        cmdEncoder.SetComputeTextureParam(shader, atrousHistory, PassShaderIDs.SRV_HitDistance, data.temporalDistanceHandle);
                        cmdEncoder.SetComputeTextureParam(shader, atrousHistory, PassShaderIDs.UAV_HitDistance, data.pendingDistanceHandle);
                        cmdEncoder.SetComputeTextureParam(shader, atrousHistory, AmbientOcclusionDenoiseUtilityData.PendingHistoryID, data.pendingOcclusionHandle);
                        cmdEncoder.DispatchCompute(shader, atrousHistory, traceGroupsX, traceGroupsY, 1);
    #if UNITY_EDITOR || UNITY_ENABLE_CHECKS
                        data.spatialXSnapshot.Record(cmdEncoder, data.pendingOcclusionHandle);
    #endif

                        int atrous = data.spatialAtrousKernel;
                        DispatchAtrousStep(cmdEncoder, shader, atrous, in data, 2u, data.pendingOcclusionHandle, data.pendingDistanceHandle, data.traceOcclusionHandle);
                        DispatchAtrousStep(cmdEncoder, shader, atrous, in data, 4u, data.traceOcclusionHandle, data.pendingDistanceHandle, data.spatialTempHandle);
                        DispatchAtrousStep(cmdEncoder, shader, atrous, in data, 8u, data.spatialTempHandle, data.pendingDistanceHandle, data.traceOcclusionHandle);
    #if UNITY_EDITOR || UNITY_ENABLE_CHECKS
                        data.spatialYSnapshot.Record(cmdEncoder, data.traceOcclusionHandle);
    #endif
                    }
                    else
                    {
                        int atrous = data.spatialAtrousKernel;
                        DispatchAtrousStep(cmdEncoder, shader, atrous, in data, 1u, data.traceOcclusionHandle, data.hitDistanceHandle, data.spatialTempHandle);
    #if UNITY_EDITOR || UNITY_ENABLE_CHECKS
                        data.spatialXSnapshot.Record(cmdEncoder, data.spatialTempHandle);
    #endif
                        DispatchAtrousStep(cmdEncoder, shader, atrous, in data, 2u, data.spatialTempHandle, data.hitDistanceHandle, data.traceOcclusionHandle);
                        DispatchAtrousStep(cmdEncoder, shader, atrous, in data, 4u, data.traceOcclusionHandle, data.hitDistanceHandle, data.spatialTempHandle);
                        DispatchAtrousStep(cmdEncoder, shader, atrous, in data, 8u, data.spatialTempHandle, data.hitDistanceHandle, data.traceOcclusionHandle);
    #if UNITY_EDITOR || UNITY_ENABLE_CHECKS
                        data.spatialYSnapshot.Record(cmdEncoder, data.traceOcclusionHandle);
    #endif
                    }
                }
            }
            else
            {
                int spatialX = data.spatialXKernel;
                using (cmdEncoder.Profile(AmbientOcclusionDenoiseUtilityData.AOSpatialXSampler))
                {
                    cmdEncoder.SetComputeTextureParam(shader, spatialX, PassShaderIDs.SRV_DepthTexture, data.traceDepthTextureHandle);
                    cmdEncoder.SetComputeTextureParam(shader, spatialX, PassShaderIDs.SRV_GBufferA, data.gBufferAHandle);
                    cmdEncoder.SetComputeTextureParam(shader, spatialX, PassShaderIDs.SRV_NormalTexture, data.traceNormalTextureHandle);
                    cmdEncoder.SetComputeTextureParam(shader, spatialX, PassShaderIDs.SRV_OcclusionTexture, spatialSourceHandle);
                    cmdEncoder.SetComputeTextureParam(shader, spatialX, AmbientOcclusionDenoiseUtilityData.UAV_SpatialTextureID, data.spatialTempHandle);
                    cmdEncoder.DispatchCompute(shader, spatialX, traceGroupsX, traceGroupsY, 1);
                }
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
                data.spatialXSnapshot.Record(cmdEncoder, data.spatialTempHandle);
#endif

                int spatialY = data.spatialYKernel;
                using (cmdEncoder.Profile(AmbientOcclusionDenoiseUtilityData.AOSpatialYSampler))
                {
                    cmdEncoder.SetComputeTextureParam(shader, spatialY, PassShaderIDs.SRV_DepthTexture, data.traceDepthTextureHandle);
                    cmdEncoder.SetComputeTextureParam(shader, spatialY, PassShaderIDs.SRV_GBufferA, data.gBufferAHandle);
                    cmdEncoder.SetComputeTextureParam(shader, spatialY, PassShaderIDs.SRV_NormalTexture, data.traceNormalTextureHandle);
                    cmdEncoder.SetComputeTextureParam(shader, spatialY, PassShaderIDs.SRV_OcclusionTexture, data.spatialTempHandle);
                    cmdEncoder.SetComputeTextureParam(shader, spatialY, AmbientOcclusionDenoiseUtilityData.UAV_SpatialTextureID, data.traceOcclusionHandle);
                    cmdEncoder.DispatchCompute(shader, spatialY, traceGroupsX, traceGroupsY, 1);
                }
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
                data.spatialYSnapshot.Record(cmdEncoder, data.traceOcclusionHandle);
#endif
            }

            if (!data.fullRes)
            {
                int upsample = data.upsampleKernel;
                using (cmdEncoder.Profile(AmbientOcclusionDenoiseUtilityData.AOUpsampleSampler))
                {
                    cmdEncoder.SetComputeTextureParam(shader, upsample, AmbientOcclusionDenoiseUtilityData.SRV_HalfResDepthTextureID, data.halfResDepthTextureHandle);
                    cmdEncoder.SetComputeTextureParam(shader, upsample, AmbientOcclusionDenoiseUtilityData.SRV_HalfResNormalTextureID, data.halfResNormalTextureHandle);
                    cmdEncoder.SetComputeTextureParam(shader, upsample, PassShaderIDs.SRV_DepthTexture, data.fullResDepthTextureHandle);
                    cmdEncoder.SetComputeTextureParam(shader, upsample, PassShaderIDs.SRV_GBufferA, data.gBufferAHandle);
                    cmdEncoder.SetComputeTextureParam(shader, upsample, PassShaderIDs.SRV_NormalTexture, data.fullResNormalTextureHandle);
                    cmdEncoder.SetComputeTextureParam(shader, upsample, PassShaderIDs.SRV_OcclusionTexture, data.traceOcclusionHandle);
                    cmdEncoder.SetComputeTextureParam(shader, upsample, AmbientOcclusionDenoiseUtilityData.UAV_UpsampleTextureID, data.outputOcclusionHandle);
                    cmdEncoder.DispatchCompute(shader, upsample, fullGroupsX, fullGroupsY, 1);
                }
            }
            else
            {
                int finalize = data.finalizeKernel;
                using (cmdEncoder.Profile(AmbientOcclusionDenoiseUtilityData.AOFinalizeSampler))
                {
                    cmdEncoder.SetComputeTextureParam(shader, finalize, PassShaderIDs.SRV_DepthTexture, data.fullResDepthTextureHandle);
                    cmdEncoder.SetComputeTextureParam(shader, finalize, PassShaderIDs.SRV_NormalTexture, data.fullResNormalTextureHandle);
                    cmdEncoder.SetComputeTextureParam(shader, finalize, PassShaderIDs.SRV_OcclusionTexture, data.traceOcclusionHandle);
                    cmdEncoder.SetComputeTextureParam(shader, finalize, AmbientOcclusionDenoiseUtilityData.UAV_UpsampleTextureID, data.outputOcclusionHandle);
                    cmdEncoder.DispatchCompute(shader, finalize, fullGroupsX, fullGroupsY, 1);
                }
            }
        }
    }
}
