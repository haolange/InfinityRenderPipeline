using InfinityTech.Rendering.AnalyticShadow;
using InfinityTech.Rendering.Decal;
using InfinityTech.Rendering.Reflection;
using InfinityTech.Rendering.RenderGraph;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.VFX;

namespace InfinityTech.Rendering.Pipeline
{
    internal struct CameraLightingUniforms
    {
        internal bool valid;
        internal ShadowUniform shadow;
        internal LightLoopUniform lightLoop;
        internal ReflectionUniform reflection;
        internal DecalUniform decal;
        internal AnalyticShadowUniform analyticShadow;
    }

    /// <summary>
    /// Scope-entry graphics pass encapsulating per-camera global state (ViewUniform, _ScreenParams, the five
    /// LightingCameraState constant buffers, APV runtime resources, and VFX camera commands).
    /// SetupCameraProperties(camera) runs via the pass's pre-graphics hook strictly between flushed command buffers
    /// inside RGExecute.ExecuteSegment right before this pass executes.
    /// </summary>
    internal sealed class CameraPreamblePass
    {
        private static readonly RGPreGraphicsExecuteAction<CameraPreamblePassData> s_BeforeGraphicsExecute =
            static (in CameraPreamblePassData data, ScriptableRenderContext scriptableRenderContext) =>
                scriptableRenderContext.SetupCameraProperties(data.camera);
        private static readonly RGTransferPassExecuteAction<CameraPreamblePassData> s_Execute =
            static (in CameraPreamblePassData data, in RGTransferEncoder encoder) => Execute(in data, encoder.m_Core.commands);

        private struct CameraPreamblePassData
        {
            public Camera camera;
            public int2 internalSize;
            public CameraUniform cameraUniform;
            public UniformBuffer<ViewUniform> viewUniform;
            public LightingCameraState lightingState;
            public CameraLightingUniforms lightingUniforms;
            public ProbeVolumeIntegration probeVolumes;
            public VolumeStack volumeStack;
            public bool temporal;
            public FrameClock clock;
            public CullingResults cullingResults;
        }

        internal void Record(RGBuilder graph, in ViewContext context, ProbeVolumeIntegration probeVolumes, in CameraLightingUniforms lightingUniforms)
        {
            RGTransferPassHandle<CameraPreamblePassData> passHandle = graph.AddTransferPass<CameraPreamblePassData>(PipelineProfiles.Get(CustomSamplerId.UploadCameraPreamble));
            passHandle.EnablePassCulling(false);
            passHandle.SetBeforeGraphicsExecuteFunc(s_BeforeGraphicsExecute);
            ref CameraPreamblePassData passData = ref passHandle.GetPassData();
            passData.camera = context.camera;
            passData.internalSize = context.dimensions.internalSize;
            passData.cameraUniform = context.cameraUniform;
            passData.viewUniform = context.state.viewUniform;
            passData.lightingState = lightingUniforms.valid ? context.state.GetLightingState() : null;
            passData.lightingUniforms = lightingUniforms;
            passData.probeVolumes = probeVolumes;
            passData.volumeStack = context.state.volumeStack;
            passData.temporal = context.policy.temporal;
            passData.clock = context.clock;
            passData.cullingResults = context.cullingResults;
            passHandle.SetExecuteFunc(s_Execute);
        }

        private static void Execute(in CameraPreamblePassData data, CommandBuffer cmd)
        {
            data.cameraUniform.SetUniformData(cmd, data.internalSize, data.viewUniform);
            if (data.lightingUniforms.valid)
            {
                data.lightingState.shadowUniform.Upload(cmd, data.lightingUniforms.shadow);
                data.lightingState.lightLoopUniform.Upload(cmd, data.lightingUniforms.lightLoop);
                data.lightingState.reflectionUniform.Upload(cmd, data.lightingUniforms.reflection);
                data.lightingState.decalUniform.Upload(cmd, data.lightingUniforms.decal);
                data.lightingState.analyticShadowUniform.Upload(cmd, data.lightingUniforms.analyticShadow);
            }
            using (PipelineCpuMarkers.s_CameraSetupProbeVolumes.Auto())
            {
                data.probeVolumes.SetupCamera(cmd, data.camera, data.volumeStack, data.temporal, data.clock);
            }
            VFXCameraXRSettings cameraXRSettings;
            cameraXRSettings.viewTotal = 1;
            cameraXRSettings.viewCount = 1;
            cameraXRSettings.viewOffset = 0;
            using (PipelineCpuMarkers.s_CameraProcessVFX.Auto())
            {
                VFXManager.ProcessCameraCommand(data.camera, cmd, cameraXRSettings, data.cullingResults);
            }
        }
    }
}
