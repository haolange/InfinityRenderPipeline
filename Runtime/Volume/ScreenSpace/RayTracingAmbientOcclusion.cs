using System;
using UnityEngine;
using UnityEngine.Rendering;
using InfinityTech.Rendering.Pipeline;

namespace InfinityTech.Rendering.Volume
{
    [Serializable, VolumeComponentMenu("Ray Tracing/Ray Traced Ambient Occlusion")]
    [SupportedOnRenderPipeline(typeof(InfinityRenderPipelineAsset))]
    public class RayTracingAmbientOcclusion : VolumeComponent, IInfinityVolumeActivity
    {
        public BoolParameter enable = new BoolParameter(false);
        [Tooltip("Low/Medium/High/Ultra use hardcoded presets for the quality parameters. Custom uses the values below.")]
        public QualityLevelParameter quality = new QualityLevelParameter(EQualityLevel.Custom);
        public ClampedFloatParameter Radius = new ClampedFloatParameter(5, 5, 10);
        public ClampedIntParameter NumRays = new ClampedIntParameter(2, 1, 32);
        public SpecularOcclusionModeParameter specularOcclusionMode = new SpecularOcclusionModeParameter(ESpecularOcclusionMode.None);

        public bool IsActive() => active && enable.value;

        public RTAOSettings Resolve()
        {
            RTAOSettings settings = quality.value == EQualityLevel.Custom
                ? new RTAOSettings { numRays = NumRays.value }
                : QualityPresets.Select(QualityPresets.RTAO, quality.value);
            settings.radius = Radius.value;
            settings.specularOcclusionMode = specularOcclusionMode.value;
            return settings;
        }
    }
}
