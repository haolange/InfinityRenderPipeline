using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace InfinityTech.Rendering.Pipeline.Editor
{
    // Strips UnifiedRayTracing shader assets from Player builds when no registered or quality RP asset enables ray tracing.
    internal sealed class RayTracingResourcesStripper : IRenderPipelineGraphicsSettingsStripper<InfinityRenderPipelineRayTracingShaders>
    {
        public bool active => true;

        public bool CanRemoveSettings(InfinityRenderPipelineRayTracingShaders settings)
        {
            if (GraphicsSettings.defaultRenderPipeline is InfinityRenderPipelineAsset defaultAsset && defaultAsset.isRayTracingEnabled)
            {
                return false;
            }

            int qualityCount = QualitySettings.count;
            for (int i = 0; i < qualityCount; ++i)
            {
                if (QualitySettings.GetRenderPipelineAssetAt(i) is InfinityRenderPipelineAsset qualityAsset && qualityAsset.isRayTracingEnabled)
                {
                    return false;
                }
            }

            return true;
        }
    }
}
