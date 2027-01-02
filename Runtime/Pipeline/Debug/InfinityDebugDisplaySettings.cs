#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
using InfinityTech.Rendering.MeshPipeline;
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using System.Runtime.CompilerServices;

namespace InfinityTech.Rendering.Pipeline
{
    public sealed class InfinityDebugDisplaySettings
    {
        public static readonly InfinityDebugDisplaySettings current = new InfinityDebugDisplaySettings();

        public bool? asyncComputeOverride;
        public InfinityDebugDisplaySettingsMesh mesh { get; } = new InfinityDebugDisplaySettingsMesh();
        public InfinityDebugDisplaySettingsTimings timings { get; } = new InfinityDebugDisplaySettingsTimings();

        private readonly ConditionalWeakTable<Camera, CameraDebugState> m_Cameras = new();
        private DebugUI.Panel m_TimingsPanel;
        private DebugUI.Panel m_MeshPanel;

        public CameraDebugState ForCamera(Camera camera) => m_Cameras.GetOrCreateValue(camera);

        public void SetCameraDebugView(Camera camera, EDebugView view)
        {
            if (camera == null || !DebugViewCatalog.AppliesTo(camera.cameraType))
                return;
            CameraDebugState state = ForCamera(camera);
            state.view = view;
            state.notice = null;
        }

        public EDebugView ResolveDebugView(Camera camera)
        {
            return camera != null && DebugViewCatalog.AppliesTo(camera.cameraType)
                && m_Cameras.TryGetValue(camera, out CameraDebugState state) ? state.view : EDebugView.None;
        }

        public void Reset()
        {
            asyncComputeOverride = null;
            mesh.Reset();
            timings.Reset();
            foreach (var pair in m_Cameras)
                pair.Value.Reset();
        }

        private static bool s_Registered;
        private static DebugDisplaySettingsVolume s_VolumeSettings;
        private static IDebugDisplaySettingsPanelDisposable s_VolumePanel;

        public static void EnsureRegistered()
        {
            if (s_Registered)
                return;

            s_Registered = true;
            // CoreRP's Volume panel: camera and component selectors, the interpolated stack values and each volume's
            // contribution. It refreshes itself through its own panel name ("Volume").
            s_VolumeSettings = new DebugDisplaySettingsVolume();
            s_VolumePanel = s_VolumeSettings.CreatePanel();
            DebugUI.Panel volume = DebugManager.instance.GetPanel(s_VolumePanel.PanelName, true);
            volume.flags = s_VolumePanel.Flags;
            volume.children.Add(s_VolumePanel.Widgets);

        }

        public IReadOnlyList<DebugUI.Panel> GetPanels(Camera camera)
        {
            CameraDebugState state = ForCamera(camera);
            if (state.panels != null)
                return state.panels;
            if (m_TimingsPanel == null)
                CreateSharedPanels();

            var rendering = new DebugUI.Panel { displayName = "Infinity Rendering" };
            var frameSettingList = new DebugUI.Foldout { displayName = "Frame Settings" };
            foreach (EFrameSetting setting in FrameSettingsUtility.All)
            {
                EFrameSetting captured = setting;
                frameSettingList.children.Add(new DebugUI.Value { displayName = captured.ToString(), getter = () => state.rendering.DescribeFrameSetting(captured) });
            }
            rendering.children.Add(frameSettingList);

            var configList = new DebugUI.Foldout { displayName = "Configuration" };
            configList.children.Add(new DebugUI.Value { displayName = "Summary", getter = () => state.rendering.DescribeConfigurationSummary() });
            configList.children.Add(new DebugUI.Value { displayName = "GBuffer A / B", getter = () => $"{EffectivePipelineConfiguration.GBufferAFormat} / {EffectivePipelineConfiguration.GBufferBFormat}" });
            configList.children.Add(new DebugUI.Value { displayName = "Scene Color / Sideband", getter = () => $"{EffectivePipelineConfiguration.SceneColorFormat} / {EffectivePipelineConfiguration.SidebandFormat}" });
            configList.children.Add(new DebugUI.Value { displayName = "Geometry Color", getter = () => state.rendering.hasConfiguration ? $"{state.rendering.lastConfiguration.geometryColorBitsPerPixel} bit" : "-" });
            configList.children.Add(new DebugUI.Value { displayName = "Depth Stencil", getter = () => state.rendering.hasConfiguration ? state.rendering.lastConfiguration.depthStencilFormat.ToString() : "-" });
            configList.children.Add(new DebugUI.Value { displayName = "Motion Vector", getter = () => EffectivePipelineConfiguration.MotionFormat.ToString() });
            configList.children.Add(new DebugUI.Value { displayName = "Temporal Backend / Mode", getter = () => state.rendering.hasTemporalRequirements ? (state.rendering.lastTemporalRequirements.isFallback ? $"{state.rendering.lastTemporalRequirements.activeBackend} [Fallback from {state.rendering.lastTemporalRequirements.requestedBackend}] ({state.rendering.lastTemporalRequirements.mode})" : $"{state.rendering.lastTemporalRequirements.activeBackend} ({state.rendering.lastTemporalRequirements.mode})") : (state.rendering.hasConfiguration ? $"{state.rendering.lastConfiguration.effectiveTemporalBackend} ({state.rendering.lastConfiguration.effectiveTemporalMode})" : "-") });
            configList.children.Add(new DebugUI.Value { displayName = "Temporal Scale / Reqs", getter = () => state.rendering.hasTemporalRequirements ? $"{state.rendering.lastTemporalRequirements.renderScale:0.00}x Phases:{state.rendering.lastTemporalRequirements.jitterPhaseCount} Motion:{state.rendering.lastTemporalRequirements.requiresMotionVectors} Reactive:{state.rendering.lastTemporalRequirements.requiresReactiveMask} MipBias:{state.rendering.lastTemporalRequirements.mipBias:0.00}" : "-" });
            rendering.children.Add(configList);

            DebugUI.Panel lighting = new DebugUI.Panel { displayName = "Infinity Lighting" };
            lighting.children.Add(new DebugUI.IntField
            {
                displayName = "Reflection Probe Index",
                tooltip = "Probe (list order of this camera) whose faces the Reflection Probe Atlas view shows.",
                getter = () => state.lighting.reflectionProbeAtlasIndex,
                setter = value => state.lighting.reflectionProbeAtlasIndex = value,
                min = () => 0,
                max = () => Mathf.Max(0, state.lighting.lastReflectionProbeCount - 1),
                isHiddenCallback = () => state.view != EDebugView.ReflectionProbeAtlas
            });
            lighting.children.Add(new DebugUI.IntField
            {
                displayName = "Complexity Range",
                tooltip = "Light or probe count shown at the red end of the complexity heat map.",
                getter = () => state.lighting.complexityRange,
                setter = value => state.lighting.complexityRange = value,
                min = () => 1,
                max = () => 256,
                isHiddenCallback = () => state.view != EDebugView.LightComplexity && state.view != EDebugView.ReflectionProbeComplexity
            });
            lighting.children.Add(new DebugUI.Value { displayName = "Directional Lights", getter = () => (object)state.lighting.lastDirectionalCount });
            lighting.children.Add(new DebugUI.Value { displayName = "Local Lights", getter = () => (object)state.lighting.lastLocalCount });
            lighting.children.Add(new DebugUI.Value { displayName = "Reflection Probes", getter = () => (object)state.lighting.lastReflectionProbeCount });
            lighting.children.Add(new DebugUI.Value { displayName = "Raster Reflections", getter = () => (object)state.lighting.lastRasterReflectionCount });
            lighting.children.Add(new DebugUI.Value { displayName = "Decals (DBuffer / Direct / Clustered)", getter = () => (object)$"{state.lighting.lastDBufferDecalCount} / {state.lighting.lastDirectDecalCount} / {state.lighting.lastClusteredDecalCount}" });
            lighting.children.Add(new DebugUI.Value { displayName = "Analytic Occluders (Clusters Ind/Dir)", getter = () => (object)$"{state.lighting.lastAnalyticOccluderCount} ({state.lighting.lastAnalyticIndirectClusterEntries}/{state.lighting.lastAnalyticDirectClusterEntries})" });
            lighting.children.Add(new DebugUI.Value { displayName = "Invalid Light Shapes", getter = () => (object)state.lighting.lastUnsupportedShapeCount });
            lighting.children.Add(new DebugUI.Value { displayName = "Lights Beyond Max Distance", getter = () => (object)state.lighting.lastDistanceCulledCount });
            lighting.children.Add(new DebugUI.Value { displayName = "Lights Without Infinity Light Data", getter = () => (object)state.lighting.lastLightsWithoutData });
            lighting.children.Add(new DebugUI.Value { displayName = "Mixed Lights Without Baked Visibility", getter = () => (object)state.lighting.lastDroppedMixedLightCount });
            lighting.children.Add(new DebugUI.Value { displayName = "Local Shadow Atlas Occupancy", getter = () => (object)$"{state.lighting.lastLocalShadowOccupancy * 100f:F1}%" });
            lighting.children.Add(new DebugUI.Value { displayName = "Local Shadow Tiles", getter = () => (object)$"{state.lighting.lastLocalShadowTiles} (1024:{state.lighting.lastLocalShadowTier1024} 512:{state.lighting.lastLocalShadowTier512} 256:{state.lighting.lastLocalShadowTier256} <=128:{state.lighting.lastLocalShadowTier128OrSmaller})" });
            lighting.children.Add(new DebugUI.Value { displayName = "Local Shadow Downgraded / Dropped", getter = () => (object)$"{state.lighting.lastLocalShadowDowngradedLights} / {state.lighting.lastLocalShadowDroppedLights}" });
            lighting.children.Add(new DebugUI.Value { displayName = "Cached Shadow Tiles", getter = () => (object)state.lighting.lastCachedShadowTiles });
            lighting.children.Add(new DebugUI.Value { displayName = "Cached Shadow Re-renders", getter = () => (object)state.lighting.lastCachedShadowRenders });
            lighting.children.Add(new DebugUI.Value { displayName = "Cached Shadow Evictions / Relocations", getter = () => (object)$"{state.lighting.lastCachedShadowEvictions} / {state.lighting.lastCachedShadowRelocations}" });
            lighting.children.Add(new DebugUI.Value { displayName = "Ray Tracing Backend", getter = () => (object)state.lighting.rayTracingBackend.ToString() });
            lighting.children.Add(new DebugUI.Value { displayName = "RTAO Record Reason", getter = () => (object)(string.IsNullOrEmpty(state.lighting.rtaoBlockReason) ? "recording" : state.lighting.rtaoBlockReason) });
            lighting.children.Add(new DebugUI.Value
            {
                displayName = "Volume Selection",
                getter = () => (object)"Preview=defaults; SceneView=unique Game additional data or ~0"
            });

            state.panels = new[] { rendering, lighting, m_TimingsPanel, m_MeshPanel };
            return state.panels;
        }

        private void CreateSharedPanels()
        {
            var state = this;
            DebugUI.Panel timingPanel = new DebugUI.Panel { displayName = "Infinity Timings" };
            timingPanel.children.Add(new DebugUI.BoolField
            {
                displayName = "Record Pass Timings",
                tooltip = "Enables the profiler recorders of every pass; values are the previous frame's, summed over cameras.",
                getter = () => state.timings.recordPassTimings,
                setter = value => state.timings.recordPassTimings = value
            });
            timingPanel.children.Add(new DebugUI.Value { displayName = "Pass Sum", getter = () => state.timings.DescribeTotal() });
            var passList = new DebugUI.Foldout { displayName = "Passes", isHiddenCallback = () => !state.timings.recordPassTimings };
            foreach (ProfilingSampler sampler in state.timings.passes)
            {
                passList.children.Add(new DebugUI.Value { displayName = sampler.name, getter = () => state.timings.Describe(sampler) });
            }
            state.timings.passAdded = sampler =>
            {
                passList.children.Add(new DebugUI.Value { displayName = sampler.name, getter = () => state.timings.Describe(sampler) });
            };
            timingPanel.children.Add(passList);

            DebugUI.Panel mesh = new DebugUI.Panel { displayName = "Infinity Mesh" };
            mesh.children.Add(new DebugUI.Value { displayName = "Entities", getter = () => (object)state.mesh.entityCount });
            mesh.children.Add(new DebugUI.Value { displayName = "Element Sets", getter = () => (object)state.mesh.elementSetCount });
            mesh.children.Add(new DebugUI.Value { displayName = "Set Elements", getter = () => (object)state.mesh.setElementCount });
            mesh.children.Add(new DebugUI.Value { displayName = "Pass Caches", getter = () => (object)state.mesh.passCacheCount });
            mesh.children.Add(new DebugUI.Value { displayName = "Cached Commands", getter = () => (object)state.mesh.commandCount });
            mesh.children.Add(new DebugUI.BoolField { displayName = "Override Mesh Backend", getter = () => state.mesh.backendOverride.HasValue,
                setter = value => state.mesh.backendOverride = value ? EMeshDrawBackendPolicy.Auto : (EMeshDrawBackendPolicy?)null });
            mesh.children.Add(new DebugUI.EnumField { displayName = "Mesh Backend", autoEnum = typeof(EMeshDrawBackendPolicy),
                getter = () => (int)(state.mesh.backendOverride ?? EMeshDrawBackendPolicy.Auto), setter = value => state.mesh.backendOverride = (EMeshDrawBackendPolicy)value,
                getIndex = () => (int)(state.mesh.backendOverride ?? EMeshDrawBackendPolicy.Auto), setIndex = value => state.mesh.backendOverride = (EMeshDrawBackendPolicy)value,
                isHiddenCallback = () => !state.mesh.backendOverride.HasValue });
            mesh.children.Add(new DebugUI.Value { displayName = "Requested Backend", getter = () => state.mesh.requestedBackend.ToString() });
            mesh.children.Add(new DebugUI.Value { displayName = "Actual Backend", getter = () => state.mesh.actualBackend.ToString() });
            mesh.children.Add(new DebugUI.Value { displayName = "Backend Reason", getter = () => state.mesh.backendReason });

            m_TimingsPanel = timingPanel;
            m_MeshPanel = mesh;
        }
    }
}
#endif
