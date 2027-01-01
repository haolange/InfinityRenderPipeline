using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;
using InfinityTech.Rendering.RenderGraph;
using InfinityTech.Rendering.Volume;

namespace InfinityTech.Rendering.Pipeline
{
    internal static class GTAOPassUtilityData
    {
        internal static readonly ProfilingSampler GTAOTraceSampler = new ProfilingSampler("Trace");
        internal static readonly float[] TemporalOffsets = { 0.0f, 0.5f, 0.25f, 0.75f };
        internal static readonly float[] TemporalDirections = { 0.0f, 0.5f, 0.25f, 0.75f };
    }

    internal sealed class GTAOPass
    {
        private readonly RGBuilder m_RGBuilder;
        private readonly InfinityRenderPipelineResources m_Resources;
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
        private readonly RenderCapturePass m_RenderCapturePass;
#endif

        internal GTAOPass(RGBuilder graph, InfinityRenderPipelineResources resources
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
            , RenderCapturePass renderCapturePass
#endif
            )
        {
            m_RGBuilder = graph;
            m_Resources = resources;
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
            m_RenderCapturePass = renderCapturePass;
#endif
        }

        private struct GTAOPassData
        {
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
            public RenderCapturePass.CaptureStageSnapshot traceSnapshot;
#endif
            public int traceKernel;
            public AmbientOcclusionDenoiseDispatchData denoise;
        }

        internal void ComputeGroundTruthOcclusion(in ViewContext context)
        {
            if (!context.features.ShouldRecord(EFrameFeature.GTAO))
            {
                return;
            }

            GTAOSettings ssao = context.volumes.screenSpaceAmbientOcclusion.Resolve();
            AmbientOcclusionDenoiseTargets targets = AmbientOcclusionDenoise.PrepareTargets(
                m_RGBuilder, in context, EFrameFeature.GTAO, false, ssao.temporalWeight);

            int temporalIndex = context.cameraUniform.rawFrameIndex & 3;
            var parameters = new OcclusionParameters
            {
                numRays = ssao.numRays,
                numSteps = ssao.numSteps,
                power = ssao.power,
                radius = ssao.radius,
                intensity = ssao.intensity,
                sharpness = ssao.sharpness,
                halfProjScale = context.cameraUniform.matrix_FlipYJitterProj.m11 * targets.traceHeight * 0.5f,
                temporalOffset = GTAOPassUtilityData.TemporalOffsets[temporalIndex],
                temporalDirection = GTAOPassUtilityData.TemporalDirections[temporalIndex],
                temporalScale = ssao.temporalScale,
                temporalWeight = ssao.temporalWeight,
                historyValid = targets.historyValid,
                resolution = new Vector4(targets.traceWidth, targets.traceHeight, 1.0f / targets.traceWidth, 1.0f / targets.traceHeight),
                upsampleSize = new Vector4(targets.fullWidth, targets.fullHeight, 1.0f / targets.fullWidth, 1.0f / targets.fullHeight),
                frameIndex = (uint)context.cameraUniform.rawFrameIndex
            };

            {
                RGComputePassHandle<GTAOPassData> passHandle = m_RGBuilder.AddComputePass<GTAOPassData>(PipelineProfiles.Get(CustomSamplerId.ComputeGroundTruthOcclusion));
                ref GTAOPassData passData = ref passHandle.GetPassData();
                passData = default;
                passData.traceKernel = m_Resources.kernels.occlusionTrace.index;
                passData.denoise = AmbientOcclusionDenoise.BindPassResources(passHandle, m_Resources, in targets, in parameters
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
                    , m_RenderCapturePass
#endif
                    );
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
                passData.traceSnapshot = m_RenderCapturePass.PrepareStageSnapshot(passHandle, ECaptureBuffer.AOTrace, targets.traceOcclusionHandle);
#endif
                passHandle.EnablePassCulling(false);
                passHandle.EnableAsyncCompute(true);
                passHandle.SetExecuteFunc((in GTAOPassData passData, in RGComputeEncoder cmdEncoder) =>
                {
                    ComputeShader shader = passData.denoise.ssaoShader;
                    cmdEncoder.SetKeyword(shader, passData.denoise.fullResKeyword, false);
                    cmdEncoder.SetKeyword(shader, passData.denoise.hitDistanceKeyword, false);
                    cmdEncoder.SetComputeConstantBufferParam(shader, AmbientOcclusionDenoiseUtilityData.CBV_OcclusionParametersID, passData.denoise.parametersHandle);

                    int trace = passData.traceKernel;
                    using (cmdEncoder.Profile(GTAOPassUtilityData.GTAOTraceSampler))
                    {
                        cmdEncoder.SetComputeTextureParam(shader, trace, PassShaderIDs.SRV_DepthTexture, passData.denoise.traceDepthTextureHandle);
                        cmdEncoder.SetComputeTextureParam(shader, trace, PassShaderIDs.SRV_GBufferA, passData.denoise.gBufferAHandle);
                        cmdEncoder.SetComputeTextureParam(shader, trace, PassShaderIDs.SRV_NormalTexture, passData.denoise.traceNormalTextureHandle);
                        cmdEncoder.SetComputeTextureParam(shader, trace, PassShaderIDs.UAV_OcclusionTexture, passData.denoise.traceOcclusionHandle);
                        cmdEncoder.DispatchCompute(shader, trace, passData.denoise.traceGroups.x, passData.denoise.traceGroups.y, 1);
                    }
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
                    passData.traceSnapshot.Record(cmdEncoder, passData.denoise.traceOcclusionHandle);
#endif

                    AmbientOcclusionDenoise.Dispatch(cmdEncoder, in passData.denoise);
                });
            }

            context.features.MarkProduced(EFrameFeature.GTAO);
        }
    }
}
