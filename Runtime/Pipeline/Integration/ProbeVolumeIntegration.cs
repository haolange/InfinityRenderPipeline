using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace InfinityTech.Rendering.Pipeline
{
    // Which light probe system feeds dynamic objects and unlightmapped surfaces.
    public enum ELightProbeSystem
    {
        [InspectorName("Light Probe Groups")]
        LegacyLightProbes = 0,
        [InspectorName("Adaptive Probe Volumes")]
        ProbeVolumes = 1,
        // The pipeline's own world-space light field (GlobalIlluminationComponent volumes), relit at runtime.
        [InspectorName("Global Illumination")]
        GlobalIllumination = 2,
    }

    /// <summary>
    /// Adaptive Probe Volume lifecycle of one pipeline instance. ProbeReferenceVolume is a CoreRP singleton that owns
    /// persistent GPU resources; it is initialized with the pipeline, and per camera its streaming, bindings and
    /// constants are set on the camera command buffer before culling and before the RenderGraph records (ARCHITECTURE.md §15:
    /// the one CoreRP-owned global binding outside the graph). Surfaces sample it under PROBE_VOLUMES_L1 / L2.
    /// SupportedRenderingFeatures.overridesLightProbeSystem / skyOcclusion are installed with the pipeline's features.
    /// </summary>
    internal sealed class ProbeVolumeIntegration : IDisposable
    {
        private static readonly GlobalKeyword s_ProbeVolumesL1 = GlobalKeyword.Create("PROBE_VOLUMES_L1");
        private static readonly GlobalKeyword s_ProbeVolumesL2 = GlobalKeyword.Create("PROBE_VOLUMES_L2");
        private static readonly int s_EnableProbeVolumes = Shader.PropertyToID("_EnableProbeVolumes");

        private static ProbeVolumeIntegration s_ResourceOwner;
        private readonly bool m_Enabled;
        private readonly ProbeVolumeSHBands m_Bands;

        public bool Enabled => m_Enabled;

        internal ProbeVolumeIntegration(in InfinityRenderPipelineAsset.Settings settings)
        {
            m_Enabled = settings.supportProbeVolume;
            m_Bands = settings.probeVolumeSHBands;
            if (m_Enabled)
            {
                if (ProbeReferenceVolume.instance.isInitialized)
                    throw new InvalidOperationException("APV already has a pipeline owner; dispose it before initializing another integration.");
                ProbeReferenceVolume.instance.Initialize(new ProbeVolumeSystemParameters
                {
                    memoryBudget = settings.probeVolumeMemoryBudget,
                    blendingMemoryBudget = settings.probeVolumeBlendingMemoryBudget,
                    shBands = settings.probeVolumeSHBands,
                    supportGPUStreaming = settings.supportProbeVolumeGPUStreaming,
                    supportDiskStreaming = settings.supportProbeVolumeDiskStreaming,
                    supportScenarios = settings.supportProbeVolumeScenarios,
                    supportScenarioBlending = settings.supportProbeVolumeScenarioBlending,
                });
                s_ResourceOwner = this;
            }
        }

        // Per camera, on the camera command buffer before culling (RenderDebug emits intermediate renderers).
        // Reflection and preview cameras do not drive streaming.
        public void SetupCamera(CommandBuffer cmd, Camera camera, VolumeStack stack, bool temporal, in FrameClock clock)
        {
            ProbeReferenceVolume volume = ProbeReferenceVolume.instance;
            volume.SetEnableStateFromSRP(m_Enabled);
            bool active = m_Enabled && volume.isInitialized;
            cmd.SetKeyword(s_ProbeVolumesL1, active && m_Bands == ProbeVolumeSHBands.SphericalHarmonicsL1);
            cmd.SetKeyword(s_ProbeVolumesL2, active && m_Bands == ProbeVolumeSHBands.SphericalHarmonicsL2);
            if (!active)
            {
                cmd.SetGlobalInt(s_EnableProbeVolumes, 0);
                return;
            }

            ProbeVolumesOptions options = stack != null ? stack.GetComponent<ProbeVolumesOptions>() : null;
            if (!clock.replay)
            {
                volume.PerformPendingOperations();
                if (camera.cameraType != CameraType.Reflection && camera.cameraType != CameraType.Preview)
                {
                    volume.UpdateCellStreaming(cmd, camera, options);
                }
            }
            volume.BindAPVRuntimeResources(cmd, true);
            volume.RenderDebug(camera, options, Texture2D.whiteTexture);
            bool hasData = volume.UpdateShaderVariablesProbeVolumes(cmd, options, temporal ? clock.frame : 0, true);
            cmd.SetGlobalInt(s_EnableProbeVolumes, hasData ? 1 : 0);
        }

        public void Dispose()
        {
            if (ReferenceEquals(s_ResourceOwner, this))
            {
                ProbeReferenceVolume.instance.Cleanup();
                s_ResourceOwner = null;
            }
        }
    }
}
