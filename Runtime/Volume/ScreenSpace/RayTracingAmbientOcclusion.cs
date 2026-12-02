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
        public ClampedFloatParameter Radius = new ClampedFloatParameter(5.0f, 0.25f, 20.0f);
        public ClampedIntParameter NumRays = new ClampedIntParameter(2, 1, 32);
        public BoolParameter HalfResolution = new BoolParameter(true);
        public ClampedFloatParameter Intensity = new ClampedFloatParameter(1.0f, 0.0f, 1.0f);
        public ClampedFloatParameter Sharpness = new ClampedFloatParameter(0.5f, 0.0f, 1.0f);
        public ClampedFloatParameter TemporalScale = new ClampedFloatParameter(1.25f, 0.5f, 4.0f);
        public ClampedFloatParameter TemporalWeight = new ClampedFloatParameter(0.9f, 0.0f, 0.99f);

        public bool IsActive() => active && enable.value;

        public RTAOSettings Resolve()
        {
            RTAOSettings settings = quality.value == EQualityLevel.Custom
                ? new RTAOSettings { numRays = NumRays.value, halfResolution = HalfResolution.value }
                : QualityPresets.Select(QualityPresets.RTAO, quality.value);
            settings.radius = Radius.value;
            settings.intensity = Intensity.value;
            settings.sharpness = Sharpness.value;
            settings.temporalScale = TemporalScale.value;
            settings.temporalWeight = TemporalWeight.value;
            return settings;
        }
    }
}
