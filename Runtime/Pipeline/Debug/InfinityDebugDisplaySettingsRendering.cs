#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
using System.Collections.Generic;
using InfinityTech.Rendering.MeshPipeline;
using InfinityTech.Rendering.Temporal;
using UnityEngine.Rendering;

namespace InfinityTech.Rendering.Pipeline
{
    public sealed class InfinityDebugDisplaySettingsRendering
    {
        public EDebugView debugView = EDebugView.None;
        // Non-serialized diagnostics override for async-compute A/B profiling (null = default, false = force graphics queue).
        public bool? asyncComputeOverride;
        // Feature state of the most recently configured camera (read-only display).
        public FrameFeatureSet lastFeatures;
        // Frame Settings of the most recently configured camera.
        public ResolvedFrameSettings lastFrameSettings;
        public bool hasFrameSettings;
        internal EffectivePipelineConfiguration lastConfiguration;
        internal bool hasConfiguration;
        internal TemporalFrameRequirements lastTemporalRequirements;
        internal bool hasTemporalRequirements;

        public void Reset()
        {
            debugView = EDebugView.None;
            asyncComputeOverride = null;
            lastFeatures = null;
            hasFrameSettings = false;
            hasConfiguration = false;
            hasTemporalRequirements = false;
        }

        internal string DescribeConfigurationSummary()
        {
            if (!hasConfiguration)
            {
                return "-";
            }
            string trc = hasTemporalRequirements
                ? $" | TRC={lastTemporalRequirements.activeBackend} ({lastTemporalRequirements.renderSize.x}x{lastTemporalRequirements.renderSize.y} -> {lastTemporalRequirements.displaySize.x}x{lastTemporalRequirements.displaySize.y})"
                : $" | TRC={lastConfiguration.effectiveTemporalBackend}";
            return $"Geometry color {lastConfiguration.geometryColorBitsPerPixel} bit | Depth={lastConfiguration.depthStencilFormat}{trc}";
        }

        public string DescribeFrameSetting(EFrameSetting setting)
        {
            if (!hasFrameSettings)
            {
                return "-";
            }
            return (lastFrameSettings.IsEnabled(setting) ? "On" : "Off") + " (" + lastFrameSettings.SourceOf(setting) + ")";
        }

        public string DescribeFeature(EFrameFeature feature)
        {
            FrameFeatureSet features = lastFeatures;
            if (features == null)
            {
                return "-";
            }
            if (!features.IsRequested(feature))
            {
                return "Off";
            }
            if (features.IsSupported(feature))
            {
                return "Records";
            }
            return "Blocked: " + features.GetUnsupportedReason(feature);
        }
    }

    public sealed class InfinityDebugDisplaySettingsLighting
    {
        public int lastDirectionalCount;
        public int lastLocalCount;
        public int lastUnsupportedShapeCount;
        public int lastDistanceCulledCount;
        // Visible native Lights without InfinityAdditionalLightData, which InfinityRP does not render.
        public int lastLightsWithoutData;
        // Mixed directional lights beyond the sideband's two baked-visibility slots.
        public int lastDroppedMixedLightCount;
        // Cached local shadow tiles drawn this frame (copied or re-rendered) and how many were re-rendered.
        public int lastCachedShadowTiles;
        public int lastCachedShadowRenders;
        public int lastCachedShadowEvictions;
        public int lastCachedShadowRelocations;
        public float lastLocalShadowOccupancy;
        public int lastLocalShadowTiles;
        public int lastLocalShadowDowngradedLights;
        public int lastLocalShadowDroppedLights;
        public int lastLocalShadowTier1024;
        public int lastLocalShadowTier512;
        public int lastLocalShadowTier256;
        public int lastLocalShadowTier128OrSmaller;
        public ERayTracingBackend rayTracingBackend;
        public string rtaoBlockReason = "URT context is not created.";
        // ReflectionProbeAtlas view: the probe (list order of the last camera) whose six faces are shown.
        public int reflectionProbeAtlasIndex;
        // Light / probe complexity views: the count shown at the hot end of the heat ramp.
        public int complexityRange = DefaultComplexityRange;
        public const int DefaultComplexityRange = 16;
        public int lastReflectionProbeCount;
        public int lastRasterReflectionCount;
        public int lastDBufferDecalCount;
        public int lastDirectDecalCount;
        public int lastClusteredDecalCount;
        public int lastAnalyticOccluderCount;
        public int lastAnalyticIndirectClusterEntries;
        public int lastAnalyticDirectClusterEntries;

        public void Reset()
        {
            reflectionProbeAtlasIndex = 0;
            complexityRange = DefaultComplexityRange;
            lastReflectionProbeCount = 0;
            lastRasterReflectionCount = 0;
            lastDBufferDecalCount = 0;
            lastDirectDecalCount = 0;
            lastClusteredDecalCount = 0;
            lastAnalyticOccluderCount = 0;
            lastAnalyticIndirectClusterEntries = 0;
            lastAnalyticDirectClusterEntries = 0;
            lastDirectionalCount = 0;
            lastLocalCount = 0;
            lastUnsupportedShapeCount = 0;
            lastDistanceCulledCount = 0;
            lastLightsWithoutData = 0;
            lastDroppedMixedLightCount = 0;
            lastCachedShadowTiles = 0;
            lastCachedShadowRenders = 0;
            lastCachedShadowEvictions = 0;
            lastCachedShadowRelocations = 0;
            lastLocalShadowOccupancy = 0f;
            lastLocalShadowTiles = 0;
            lastLocalShadowDowngradedLights = 0;
            lastLocalShadowDroppedLights = 0;
            lastLocalShadowTier1024 = 0;
            lastLocalShadowTier512 = 0;
            lastLocalShadowTier256 = 0;
            lastLocalShadowTier128OrSmaller = 0;
            rayTracingBackend = ERayTracingBackend.Unavailable;
            rtaoBlockReason = "URT context is not created.";
        }
    }

    public sealed class InfinityDebugDisplaySettingsTimings
    {
        private readonly Dictionary<string, ProfilingSampler> m_Passes = new();
        private readonly Dictionary<ProfilingSampler, List<ProfilingSampler>> m_ByLabel = new();
        private bool m_RecordPassTimings;
        internal IEnumerable<ProfilingSampler> passes => m_Passes.Values;
        internal System.Action<ProfilingSampler> passAdded;

        // One row per observed graph path. A shared pass may run under more than one feature.
        internal void Register(ProfilingSampler label, ProfilingSampler qualified)
        {
            if (!m_Passes.TryAdd(qualified.name, qualified))
            {
                return;
            }
            if (!m_ByLabel.TryGetValue(label, out List<ProfilingSampler> instances))
            {
                instances = new List<ProfilingSampler>(1);
                m_ByLabel.Add(label, instances);
            }
            instances.Add(qualified);
            qualified.enableRecording = m_RecordPassTimings;
            passAdded?.Invoke(qualified);
        }

        // Turns the ProfilingSampler recorders of every pass on or off (ProfilingSampler.enableRecording).
        public bool recordPassTimings
        {
            get => m_RecordPassTimings;
            set
            {
                if (m_RecordPassTimings == value)
                {
                    return;
                }
                m_RecordPassTimings = value;
                foreach (ProfilingSampler sampler in m_Passes.Values)
                {
                    sampler.enableRecording = value;
                }
            }
        }

        // "GPU 0.123 ms / CPU 0.045 ms" for one pass; "-" while recording is off or the pass did not run.
        public string Describe(CustomSamplerId id)
        {
            if (!m_RecordPassTimings || (uint)id >= (uint)CustomSamplerId.Max)
            {
                return "-";
            }
            ProfilingSampler label = PipelineProfiles.Get(id);
            if (label == null || !m_ByLabel.TryGetValue(label, out var instances))
            {
                return "-";
            }
            float gpu = 0;
            float cpu = 0;
            foreach (ProfilingSampler sampler in instances)
            {
                gpu += sampler.gpuElapsedTime;
                cpu += sampler.cpuElapsedTime;
            }
            return Format(gpu, cpu);
        }

        internal string Describe(ProfilingSampler sampler)
        {
            if (!m_RecordPassTimings)
            {
                return "-";
            }
            return Format(sampler.gpuElapsedTime, sampler.cpuElapsedTime);
        }

        private static string Format(float gpu, float cpu)
        {
            if (gpu <= 0 && cpu <= 0)
            {
                return "-";
            }
            return $"GPU {gpu:F3} ms / CPU {cpu:F3} ms";
        }

        public string DescribeTotal()
        {
            if (!m_RecordPassTimings)
            {
                return "-";
            }
            float gpu = 0;
            foreach (ProfilingSampler sampler in m_Passes.Values)
            {
                gpu += sampler.gpuElapsedTime;
            }
            return $"GPU {gpu:F3} ms";
        }

        public void Reset()
        {
            recordPassTimings = false;
        }
    }

    public sealed class InfinityDebugDisplaySettingsMesh
    {
        public EMeshDrawBackendPolicy? backendOverride;
        public EMeshDrawBackendPolicy requestedBackend
        {
            get;
            internal set;
        }
        public EMeshDrawBackendPolicy actualBackend
        {
            get;
            internal set;
        }
        public string backendReason { get; internal set; } = "Not recorded";
        public int entityCount
        {
            get;
            internal set;
        }
        public int elementSetCount
        {
            get;
            internal set;
        }
        public int setElementCount
        {
            get;
            internal set;
        }
        public int passCacheCount
        {
            get;
            internal set;
        }
        public int commandCount
        {
            get;
            internal set;
        }

        public void Reset()
        {
            backendOverride = null;
        }
    }
}
#endif
