using System;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.UnifiedRayTracing;
using InfinityTech.Core;
using InfinityTech.Rendering.GPUResource;
using InfinityTech.Rendering.RenderGraph;
using InfinityTech.Rendering.Volume;

namespace InfinityTech.Rendering.Pipeline
{
#if UNITY_6000_7_OR_NEWER
    [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup]
#endif
    internal static class RTAOPassUtilityData
    {
        internal static readonly ProfilingSampler BuildSceneSampler = new ProfilingSampler("BuildAccelerationStructure");
        private static readonly ProfilingSampler s_HardwareTrace = new ProfilingSampler("TraceHardware");
        private static readonly ProfilingSampler s_ComputeTrace = new ProfilingSampler("TraceCompute");

        internal static ProfilingSampler TraceSampler(ERayTracingBackend backend) => backend switch
        {
            ERayTracingBackend.Hardware => s_HardwareTrace,
            ERayTracingBackend.Compute => s_ComputeTrace,
            _ => throw new ArgumentOutOfRangeException(nameof(backend))
        };

        internal static readonly int NumRaysID = Shader.PropertyToID("RTAO_NumRays");
        internal static readonly int RadiusID = Shader.PropertyToID("RTAO_Radius");
        internal static readonly int ResolutionID = Shader.PropertyToID("RTAO_Resolution");
        internal static readonly int FullResolutionID = Shader.PropertyToID("RTAO_FullResolution");
        internal static readonly int HalfResID = Shader.PropertyToID("RTAO_HalfRes");
        internal static readonly int FrameIndexID = Shader.PropertyToID("RTAO_FrameIndex");
        internal static readonly int FarDepthID = Shader.PropertyToID("RTAO_FarDepth");
        internal static readonly int RankingTileID = Shader.PropertyToID("_Ranking_Tile");
        internal static readonly int ScramblingTileID = Shader.PropertyToID("_Scrambled_Tile");
        internal static readonly int OwenScrambledSobolID = Shader.PropertyToID("_ScrambledOwen_Noise");
        // The UnifiedRayTracing shader takes its inputs through the backend's own binding calls, not the global ViewUniform buffer.
        internal static readonly int InvViewFlipYJitterProjID = Shader.PropertyToID("Matrix_InvViewFlipYJitterProj");
    }

    internal sealed class RTAOPass
    {
        private readonly RGBuilder m_RGBuilder;
        private readonly InfinityRenderPipelineResources m_Resources;
        private readonly InfinityRayTracingEnvironment m_RayTracing;
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
        private readonly RenderCapturePass m_RenderCapturePass;
#endif

        internal RTAOPass(
            RGBuilder graph,
            InfinityRenderPipelineResources resources,
            InfinityRayTracingEnvironment rayTracing
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
            , RenderCapturePass renderCapturePass
#endif
            )
        {
            m_RGBuilder = graph;
            m_Resources = resources;
            m_RayTracing = rayTracing;
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
            m_RenderCapturePass = renderCapturePass;
#endif
        }

        private struct RTAOPassData
        {
            public ProfilingSampler traceSampler;
            public int2 traceResolution;
            public int2 fullResolution;
            public int numRays;
            public float radius;
            public bool halfRes;
            public bool buildAccel;
            public int frameIndex;
            public float farDepth;
            public Matrix4x4 invView;
            public IRayTracingShader shader;
            public IRayTracingAccelStruct accel;
            public GraphicsBuffer buildScratch;
            public GraphicsBuffer traceScratch;
            public Texture2D rankingTile;
            public Texture2D scramblingTile;
            public Texture2D owenScrambledSobol;
            public RGTextureHandle depthTextureHandle;
            public RGTextureHandle normalTextureHandle;
            public RGTextureHandle gBufferAHandle;
            public RGTextureHandle occlusionTextureHandle;
            public RGTextureHandle hitDistanceHandle;
        }

        internal void TraceOcclusion(in ViewContext context)
        {
            if (!context.features.ShouldRecord(EFrameFeature.RTAO))
            {
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
                InfinityDebugDisplaySettings.current.lighting.rayTracingBackend = m_RayTracing != null ? m_RayTracing.BackendKind : ERayTracingBackend.Unavailable;
                InfinityDebugDisplaySettings.current.lighting.rtaoBlockReason = m_RayTracing != null ? m_RayTracing.BlockReason : string.Empty;
#endif
                return;
            }

            RayTracingAmbientOcclusion settings = context.volumes.rayTracingAmbientOcclusion;
            if (!GraphicsUtility.VolumeComponentActive(settings))
            {
                throw new InvalidOperationException("InfinityRP: RTAO is marked to produce but the Volume is inactive.");
            }

            InfinityRayTracingEnvironment env = m_RayTracing;
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
            InfinityDebugDisplaySettings.current.lighting.rayTracingBackend = env != null ? env.BackendKind : ERayTracingBackend.Unavailable;
            InfinityDebugDisplaySettings.current.lighting.rtaoBlockReason = env != null ? env.BlockReason : string.Empty;
#endif
            if (env == null || !env.IsReady || env.InstanceCount == 0 || env.Shader == null || env.Accel == null)
            {
                string reason = env != null ? env.BlockReason : "URT environment is missing.";
                throw new InvalidOperationException("InfinityRP: RTAO is active but UnifiedRayTracing accel/shader is not ready: " + reason);
            }

            using var featureScope = m_RGBuilder.Profile(ProfilingSampler.Get(EFeatureProfileId.AmbientOcclusion));
            RTAOSettings resolved = settings.Resolve();
            bool fullRes = !resolved.halfResolution;
            AmbientOcclusionDenoiseTargets targets = AmbientOcclusionDenoise.PrepareTargets(
                m_RGBuilder, in context, EFrameFeature.RTAO, fullRes, resolved.temporalWeight, allocateHitDistance: true);

            {
                RGRayTracingPassHandle<RTAOPassData> passHandle = m_RGBuilder.AddRayTracingPass<RTAOPassData>(PipelineProfiles.Get(CustomSamplerId.RayTracingOcclusion));
                ref RTAOPassData passData = ref passHandle.GetPassData();
                passData = default;
                passData.traceSampler = RTAOPassUtilityData.TraceSampler(env.BackendKind);
                passData.traceResolution = new int2(targets.traceWidth, targets.traceHeight);
                passData.fullResolution = new int2(targets.fullWidth, targets.fullHeight);
                passData.numRays = resolved.numRays;
                passData.radius = resolved.radius;
                passData.halfRes = !fullRes;
                passData.buildAccel = env.NeedsBuild;
                if (passData.buildAccel)
                {
                    passHandle.SetQueueObserver(env);
                }
                passData.frameIndex = context.cameraUniform.rawFrameIndex;
                passData.farDepth = GraphicsConventions.SampledFarDepth;
                passData.invView = context.cameraUniform.matrix_InvViewFlipYJitterProj;
                passData.shader = env.Shader;
                passData.accel = env.Accel;
                passData.buildScratch = passData.buildAccel ? env.PrepareBuildScratch() : null;
                passData.traceScratch = env.PrepareTraceScratch((uint)targets.traceWidth, (uint)targets.traceHeight);
                passData.rankingTile = m_Resources.textures.blueNoiseRankingTile;
                passData.scramblingTile = m_Resources.textures.blueNoiseScramblingTile;
                passData.owenScrambledSobol = m_Resources.textures.blueNoiseOwenScrambledSobol;
                passData.depthTextureHandle = passHandle.ReadTexture(targets.traceDepthTextureHandle);
                passData.gBufferAHandle = passHandle.ReadTexture(targets.gBufferAHandle);
                passData.normalTextureHandle = passHandle.ReadTexture(targets.traceNormalTextureHandle);
                passData.occlusionTextureHandle = passHandle.WriteTexture(targets.traceOcclusionHandle);
                passData.hitDistanceHandle = passHandle.WriteTexture(targets.hitDistanceHandle);
                passHandle.EnablePassCulling(false);
                passHandle.SetExecuteFunc((in RTAOPassData data, in RGRaytracingEncoder cmdEncoder) =>
                {
                    if (data.buildAccel)
                    {
                        using var buildScope = cmdEncoder.Profile(RTAOPassUtilityData.BuildSceneSampler);
                        cmdEncoder.BuildUnifiedAccel(data.accel, data.buildScratch);
                    }

                    using var traceScope = cmdEncoder.Profile(data.traceSampler);
                    cmdEncoder.SetUnifiedAccelerationStructure(data.shader, string.Empty, data.accel);
                    cmdEncoder.SetUnifiedInt(data.shader, RTAOPassUtilityData.NumRaysID, data.numRays);
                    cmdEncoder.SetUnifiedFloat(data.shader, RTAOPassUtilityData.RadiusID, data.radius);
                    cmdEncoder.SetUnifiedInt(data.shader, RTAOPassUtilityData.HalfResID, data.halfRes ? 1 : 0);
                    cmdEncoder.SetUnifiedInt(data.shader, RTAOPassUtilityData.FrameIndexID, data.frameIndex);
                    cmdEncoder.SetUnifiedFloat(data.shader, RTAOPassUtilityData.FarDepthID, data.farDepth);
                    cmdEncoder.SetUnifiedVector(data.shader, RTAOPassUtilityData.ResolutionID,
                        new Vector4(data.traceResolution.x, data.traceResolution.y, 1.0f / data.traceResolution.x, 1.0f / data.traceResolution.y));
                    cmdEncoder.SetUnifiedVector(data.shader, RTAOPassUtilityData.FullResolutionID,
                        new Vector4(data.fullResolution.x, data.fullResolution.y, 1.0f / data.fullResolution.x, 1.0f / data.fullResolution.y));
                    cmdEncoder.SetUnifiedMatrix(data.shader, RTAOPassUtilityData.InvViewFlipYJitterProjID, data.invView);
                    cmdEncoder.SetUnifiedTexture(data.shader, RTAOPassUtilityData.RankingTileID, data.rankingTile, TextureView.Whole(data.rankingTile));
                    cmdEncoder.SetUnifiedTexture(data.shader, RTAOPassUtilityData.ScramblingTileID, data.scramblingTile, TextureView.Whole(data.scramblingTile));
                    cmdEncoder.SetUnifiedTexture(data.shader, RTAOPassUtilityData.OwenScrambledSobolID, data.owenScrambledSobol, TextureView.Whole(data.owenScrambledSobol));
                    cmdEncoder.SetUnifiedTexture(data.shader, PassShaderIDs.SRV_DepthTexture, data.depthTextureHandle);
                    cmdEncoder.SetUnifiedTexture(data.shader, PassShaderIDs.SRV_GBufferA, data.gBufferAHandle);
                    cmdEncoder.SetUnifiedTexture(data.shader, PassShaderIDs.SRV_NormalTexture, data.normalTextureHandle);
                    cmdEncoder.SetUnifiedTexture(data.shader, PassShaderIDs.UAV_OcclusionTexture, data.occlusionTextureHandle);
                    cmdEncoder.SetUnifiedTexture(data.shader, PassShaderIDs.UAV_HitDistance, data.hitDistanceHandle);
                    cmdEncoder.DispatchUnified(data.shader, data.traceScratch, (uint)data.traceResolution.x, (uint)data.traceResolution.y, 1u);
                });
            }

            var denoiseParameters = new OcclusionParameters
            {
                numRays = resolved.numRays,
                numSteps = 1,
                power = 1.0f,
                radius = resolved.radius,
                intensity = resolved.intensity,
                sharpness = resolved.sharpness,
                halfProjScale = context.cameraUniform.matrix_FlipYJitterProj.m11 * targets.traceHeight * 0.5f,
                temporalOffset = 0.0f,
                temporalDirection = 0.0f,
                temporalScale = resolved.temporalScale,
                temporalWeight = resolved.temporalWeight,
                historyValid = targets.historyValid,
                resolution = new Vector4(targets.traceWidth, targets.traceHeight, 1.0f / targets.traceWidth, 1.0f / targets.traceHeight),
                upsampleSize = new Vector4(targets.fullWidth, targets.fullHeight, 1.0f / targets.fullWidth, 1.0f / targets.fullHeight),
                frameIndex = (uint)context.cameraUniform.rawFrameIndex
            };

            AmbientOcclusionDenoise.RecordStandalonePass(m_RGBuilder, m_Resources, in targets, in denoiseParameters
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
                , m_RenderCapturePass
#endif
                );

            context.features.MarkProduced(EFrameFeature.RTAO);
        }
    }
}
