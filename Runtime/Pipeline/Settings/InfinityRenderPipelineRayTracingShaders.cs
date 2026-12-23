using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace InfinityTech.Rendering.Pipeline
{
    // Unified Ray Tracing shader assets included cleanly in Player builds when ray tracing is active.
    // RayTracingResourcesStripper strips this container from builds where no active asset enables ray tracing.
    [Serializable]
    [SupportedOnRenderPipeline(typeof(InfinityRenderPipelineAsset))]
    public sealed class InfinityRenderPipelineRayTracingShaders : IRenderPipelineResources, IRenderPipelineGraphicsSettings
    {
        [SerializeField] private int m_Version = 1;
        public int version => m_Version;
        public bool isAvailableInPlayerBuild => true;

        internal const string VisibilityRTAOPath = "Shaders/RayTracing/VisibilityRTAO.urtshader";

        [ResourcePath(VisibilityRTAOPath)]
        public ComputeShader visibilityRTAOComputeShader;

        [ResourcePath(VisibilityRTAOPath)]
        public RayTracingShader visibilityRTAORayTracingShader;
    }
}
