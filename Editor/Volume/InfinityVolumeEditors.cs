using UnityEditor;
using UnityEditor.Rendering;
using UnityEngine;
using InfinityTech.Rendering.Volume;
using InfinityTech.Rendering.Pipeline;

namespace InfinityTech.Rendering.Editor
{
    [CustomEditor(typeof(ColorGrading))]
    internal sealed class ColorGradingEditor : VolumeComponentEditor
    {
        private SerializedDataParameter m_Temp;
        private SerializedDataParameter m_Tint;
        private SerializedDataParameter m_Sat, m_Contrast, m_Gamma, m_Gain, m_Offset;
        private SerializedDataParameter m_SatS, m_ContrastS, m_GammaS, m_GainS, m_OffsetS, m_ShadowsMax;
        private SerializedDataParameter m_SatM, m_ContrastM, m_GammaM, m_GainM, m_OffsetM;
        private SerializedDataParameter m_SatH, m_ContrastH, m_GammaH, m_GainH, m_OffsetH, m_HighlightsMin, m_HighlightsMax;
        private SerializedDataParameter m_Blue, m_Expand;

        public override void OnEnable()
        {
            var o = new PropertyFetcher<ColorGrading>(serializedObject);
            m_Temp = Unpack(o.Find(x => x.Temp));
            m_Tint = Unpack(o.Find(x => x.Tint));
            m_Sat = Unpack(o.Find(x => x.ColorSaturation));
            m_Contrast = Unpack(o.Find(x => x.ColorContrast));
            m_Gamma = Unpack(o.Find(x => x.ColorGamma));
            m_Gain = Unpack(o.Find(x => x.ColorGain));
            m_Offset = Unpack(o.Find(x => x.ColorOffset));
            m_SatS = Unpack(o.Find(x => x.ColorSaturationShadows));
            m_ContrastS = Unpack(o.Find(x => x.ColorContrastShadows));
            m_GammaS = Unpack(o.Find(x => x.ColorGammaShadows));
            m_GainS = Unpack(o.Find(x => x.ColorGainShadows));
            m_OffsetS = Unpack(o.Find(x => x.ColorOffsetShadows));
            m_ShadowsMax = Unpack(o.Find(x => x.ShadowsMax));
            m_SatM = Unpack(o.Find(x => x.ColorSaturationMidtones));
            m_ContrastM = Unpack(o.Find(x => x.ColorContrastMidtones));
            m_GammaM = Unpack(o.Find(x => x.ColorGammaMidtones));
            m_GainM = Unpack(o.Find(x => x.ColorGainMidtones));
            m_OffsetM = Unpack(o.Find(x => x.ColorOffsetMidtones));
            m_SatH = Unpack(o.Find(x => x.ColorSaturationHighlights));
            m_ContrastH = Unpack(o.Find(x => x.ColorContrastHighlights));
            m_GammaH = Unpack(o.Find(x => x.ColorGammaHighlights));
            m_GainH = Unpack(o.Find(x => x.ColorGainHighlights));
            m_OffsetH = Unpack(o.Find(x => x.ColorOffsetHighlights));
            m_HighlightsMin = Unpack(o.Find(x => x.HighlightsMin));
            m_HighlightsMax = Unpack(o.Find(x => x.HighlightsMax));
            m_Blue = Unpack(o.Find(x => x.BlueCorrection));
            m_Expand = Unpack(o.Find(x => x.ExpandGamut));
        }

        public override void OnInspectorGUI()
        {
            PropertyField(m_Temp, new GUIContent("Temperature"));
            PropertyField(m_Tint);
            EditorGUILayout.LabelField("Global", EditorStyles.boldLabel);
            PropertyField(m_Sat);
            PropertyField(m_Contrast);
            PropertyField(m_Gamma);
            PropertyField(m_Gain);
            PropertyField(m_Offset);
            EditorGUILayout.LabelField("Shadows", EditorStyles.boldLabel);
            PropertyField(m_SatS);
            PropertyField(m_ContrastS);
            PropertyField(m_GammaS);
            PropertyField(m_GainS);
            PropertyField(m_OffsetS);
            PropertyField(m_ShadowsMax);
            EditorGUILayout.LabelField("Midtones", EditorStyles.boldLabel);
            PropertyField(m_SatM);
            PropertyField(m_ContrastM);
            PropertyField(m_GammaM);
            PropertyField(m_GainM);
            PropertyField(m_OffsetM);
            EditorGUILayout.LabelField("Highlights", EditorStyles.boldLabel);
            PropertyField(m_SatH);
            PropertyField(m_ContrastH);
            PropertyField(m_GammaH);
            PropertyField(m_GainH);
            PropertyField(m_OffsetH);
            PropertyField(m_HighlightsMin);
            PropertyField(m_HighlightsMax);
            PropertyField(m_Blue);
            PropertyField(m_Expand);
        }
    }

    [CustomEditor(typeof(FilmTonemap))]
    internal sealed class FilmTonemapEditor : VolumeComponentEditor
    {
        private SerializedDataParameter m_Mode, m_Slope, m_Toe, m_Shoulder, m_Black, m_White;

        public override void OnEnable()
        {
            var o = new PropertyFetcher<FilmTonemap>(serializedObject);
            m_Mode = Unpack(o.Find(x => x.mode));
            m_Slope = Unpack(o.Find(x => x.slope));
            m_Toe = Unpack(o.Find(x => x.toe));
            m_Shoulder = Unpack(o.Find(x => x.shoulder));
            m_Black = Unpack(o.Find(x => x.blackClip));
            m_White = Unpack(o.Find(x => x.whiteClip));
        }

        public override void OnInspectorGUI()
        {
            PropertyField(m_Mode);
            if (((FilmTonemap)target).mode.value == EFilmTonemapMode.None)
            {
                EditorGUILayout.HelpBox("None disables tonemapping. A scene Volume that does not override the mode inherits the default profile, which is ACES.", MessageType.Info);
                return;
            }
            PropertyField(m_Slope);
            PropertyField(m_Toe);
            PropertyField(m_Shoulder);
            PropertyField(m_Black);
            PropertyField(m_White);
        }
    }

    [CustomEditor(typeof(Exposure))]
    internal sealed class ExposureEditor : VolumeComponentEditor
    {
        private SerializedDataParameter m_Mode, m_Ev, m_Adapt, m_Low, m_High;

        public override void OnEnable()
        {
            var o = new PropertyFetcher<Exposure>(serializedObject);
            m_Mode = Unpack(o.Find(x => x.mode));
            m_Ev = Unpack(o.Find(x => x.evCompensation));
            m_Adapt = Unpack(o.Find(x => x.adaptSpeed));
            m_Low = Unpack(o.Find(x => x.lowPercentile));
            m_High = Unpack(o.Find(x => x.highPercentile));
        }

        public override void OnInspectorGUI()
        {
            PropertyField(m_Mode);
            PropertyField(m_Ev);
            if (((Exposure)target).mode.value == EExposureMode.Auto)
            {
                PropertyField(m_Adapt);
                PropertyField(m_Low);
                PropertyField(m_High);
            }
        }
    }

    [CustomEditor(typeof(SubsurfaceScattering))]
    internal sealed class SubsurfaceScatteringEditor : VolumeComponentEditor
    {
        private SerializedDataParameter m_Enable, m_Samples;

        public override void OnEnable()
        {
            var o = new PropertyFetcher<SubsurfaceScattering>(serializedObject);
            m_Enable = Unpack(o.Find(x => x.enable));
            m_Samples = Unpack(o.Find(x => x.numSamples));
        }

        public override void OnInspectorGUI()
        {
            PropertyField(m_Enable);
            PropertyField(m_Samples, new GUIContent("Quality Samples"));
            EditorGUILayout.HelpBox("Distance, albedo, and max radius live on Diffusion Profiles assigned to the RP Asset.", MessageType.Info);
        }
    }

    [CustomEditor(typeof(RayTracingAmbientOcclusion))]
    internal sealed class RayTracingAmbientOcclusionEditor : InfinityQualityVolumeEditor
    {
        private SerializedDataParameter m_Enable, m_Radius, m_Intensity, m_Rays, m_HalfResolution, m_Sharpness, m_TemporalScale, m_TemporalWeight;

        public override void OnEnable()
        {
            var o = new PropertyFetcher<RayTracingAmbientOcclusion>(serializedObject);
            m_Enable = Unpack(o.Find(x => x.enable));
            SetQualityParameter(Unpack(o.Find(x => x.quality)));
            m_Radius = Unpack(o.Find(x => x.Radius));
            m_Intensity = Unpack(o.Find(x => x.Intensity));
            m_Rays = Unpack(o.Find(x => x.NumRays));
            m_HalfResolution = Unpack(o.Find(x => x.HalfResolution));
            m_Sharpness = Unpack(o.Find(x => x.Sharpness));
            m_TemporalScale = Unpack(o.Find(x => x.TemporalScale));
            m_TemporalWeight = Unpack(o.Find(x => x.TemporalWeight));
        }

        public override void OnInspectorGUI()
        {
            PropertyField(m_Enable);
            if (!SystemInfo.supportsRayTracing)
                EditorGUILayout.HelpBox("This machine has no hardware RT. Infinity uses CoreRP UnifiedRayTracing compute on Metal.", MessageType.Info);
            PropertyField(m_Radius);
            PropertyField(m_Intensity);
            EditorGUILayout.LabelField("Quality", EditorStyles.boldLabel);
            DrawQuality();
            QualityField(m_Rays, l => Preset(l).numRays);
            QualityField(m_HalfResolution, l => Preset(l).halfResolution);
            EditorGUILayout.LabelField("Denoise", EditorStyles.boldLabel);
            PropertyField(m_Sharpness, new GUIContent("Spatial Sharpness"));
            PropertyField(m_TemporalScale);
            PropertyField(m_TemporalWeight);
        }

        private static RTAOSettings Preset(EQualityLevel level) => QualityPresets.Select(QualityPresets.RTAO, level);

        protected override void CopyPresetToCustom(EQualityLevel level)
        {
            RTAOSettings preset = Preset(level);
            Set(m_Rays, preset.numRays);
            Set(m_HalfResolution, preset.halfResolution);
        }
    }

    [CustomEditor(typeof(Bloom))]
    internal sealed class BloomEditor : VolumeComponentEditor
    {
        private SerializedDataParameter m_Threshold, m_Intensity, m_Scatter;
        public override void OnEnable()
        {
            var o = new PropertyFetcher<Bloom>(serializedObject);
            m_Threshold = Unpack(o.Find(x => x.threshold));
            m_Intensity = Unpack(o.Find(x => x.intensity));
            m_Scatter = Unpack(o.Find(x => x.scatter));
        }
        public override void OnInspectorGUI()
        {
            PropertyField(m_Threshold);
            PropertyField(m_Intensity);
            PropertyField(m_Scatter);
        }
    }

    [CustomEditor(typeof(Vignette))]
    internal sealed class VignetteEditor : VolumeComponentEditor
    {
        private SerializedDataParameter m_Intensity, m_Smoothness;
        public override void OnEnable()
        {
            var o = new PropertyFetcher<Vignette>(serializedObject);
            m_Intensity = Unpack(o.Find(x => x.intensity));
            m_Smoothness = Unpack(o.Find(x => x.smoothness));
        }
        public override void OnInspectorGUI()
        {
            PropertyField(m_Intensity);
            PropertyField(m_Smoothness);
        }
    }

    [CustomEditor(typeof(FilmGrain))]
    internal sealed class FilmGrainEditor : VolumeComponentEditor
    {
        private SerializedDataParameter m_Intensity, m_Response;
        public override void OnEnable()
        {
            var o = new PropertyFetcher<FilmGrain>(serializedObject);
            m_Intensity = Unpack(o.Find(x => x.intensity));
            m_Response = Unpack(o.Find(x => x.response));
        }
        public override void OnInspectorGUI()
        {
            PropertyField(m_Intensity);
            PropertyField(m_Response);
        }
    }

    [CustomEditor(typeof(ScreenSpaceReflection))]
    internal sealed class ScreenSpaceReflectionEditor : InfinityQualityVolumeEditor
    {
        private SerializedDataParameter m_Enable, m_TraceBehind, m_TowardRay, m_MaxRoughness, m_Fade;
        private SerializedDataParameter m_HalfResolution, m_MirrorRoughness, m_LinearRoughness, m_HiZSteps, m_LinearSteps, m_BinarySteps;
        private SerializedDataParameter m_ResolveSamples, m_Samples, m_ResolveRadius, m_BrdfBias, m_TemporalWeight, m_TemporalScale, m_SpatialPasses;
        public override void OnEnable()
        {
            var o = new PropertyFetcher<ScreenSpaceReflection>(serializedObject);
            m_Enable = Unpack(o.Find(x => x.enable));
            m_TraceBehind = Unpack(o.Find(x => x.TraceBehind));
            m_TowardRay = Unpack(o.Find(x => x.TowardRay));
            m_MaxRoughness = Unpack(o.Find(x => x.MaxRoughness));
            m_Fade = Unpack(o.Find(x => x.fade));
            SetQualityParameter(Unpack(o.Find(x => x.quality)));
            m_HalfResolution = Unpack(o.Find(x => x.HalfResolution));
            m_MirrorRoughness = Unpack(o.Find(x => x.MirrorRoughness));
            m_LinearRoughness = Unpack(o.Find(x => x.LinearRoughness));
            m_HiZSteps = Unpack(o.Find(x => x.NumSteps));
            m_LinearSteps = Unpack(o.Find(x => x.LinearSteps));
            m_BinarySteps = Unpack(o.Find(x => x.BinarySearchSteps));
            m_ResolveSamples = Unpack(o.Find(x => x.ResolveSamples));
            m_Samples = Unpack(o.Find(x => x.Samples));
            m_ResolveRadius = Unpack(o.Find(x => x.ResolveRadius));
            m_BrdfBias = Unpack(o.Find(x => x.BrdfBias));
            m_TemporalWeight = Unpack(o.Find(x => x.TemporalWeight));
            m_TemporalScale = Unpack(o.Find(x => x.TemporalScale));
            m_SpatialPasses = Unpack(o.Find(x => x.SpatialPasses));
        }
        public override void OnInspectorGUI()
        {
            PropertyField(m_Enable);
            PropertyField(m_TraceBehind);
            PropertyField(m_TowardRay);
            PropertyField(m_MaxRoughness);
            PropertyField(m_Fade);
            EditorGUILayout.LabelField("Quality", EditorStyles.boldLabel);
            DrawQuality();
            QualityField(m_HalfResolution, l => Preset(l).halfResolution);
            QualityField(m_MirrorRoughness, l => Preset(l).mirrorRoughness);
            QualityField(m_LinearRoughness, l => Preset(l).linearRoughness);
            QualityField(m_HiZSteps, l => Preset(l).hiZSteps);
            QualityField(m_LinearSteps, l => Preset(l).linearSteps);
            QualityField(m_BinarySteps, l => Preset(l).binarySteps);
            QualityField(m_ResolveSamples, l => Preset(l).resolveSamples);
            QualityField(m_Samples, l => Preset(l).samples);
            QualityField(m_ResolveRadius, l => Preset(l).resolveRadius);
            QualityField(m_BrdfBias, l => Preset(l).brdfBias);
            QualityField(m_TemporalWeight, l => Preset(l).temporalWeight);
            QualityField(m_TemporalScale, l => Preset(l).temporalClampScale);
            QualityField(m_SpatialPasses, l => Preset(l).spatialPasses);
        }
        private static SSRSettings Preset(EQualityLevel level) => QualityPresets.Select(QualityPresets.SSR, level);
        protected override void CopyPresetToCustom(EQualityLevel level)
        {
            SSRSettings preset = Preset(level);
            Set(m_HalfResolution, preset.halfResolution);
            Set(m_MirrorRoughness, preset.mirrorRoughness);
            Set(m_LinearRoughness, preset.linearRoughness);
            Set(m_HiZSteps, preset.hiZSteps);
            Set(m_LinearSteps, preset.linearSteps);
            Set(m_BinarySteps, preset.binarySteps);
            Set(m_ResolveSamples, preset.resolveSamples);
            Set(m_Samples, preset.samples);
            Set(m_ResolveRadius, preset.resolveRadius);
            Set(m_BrdfBias, preset.brdfBias);
            Set(m_TemporalWeight, preset.temporalWeight);
            Set(m_TemporalScale, preset.temporalClampScale);
            Set(m_SpatialPasses, preset.spatialPasses);
        }
    }

    [CustomEditor(typeof(ScreenSpaceIndirectDiffuse))]
    internal sealed class ScreenSpaceIndirectDiffuseEditor : InfinityQualityVolumeEditor
    {
        private SerializedDataParameter m_Enable, m_DenoiseMode, m_TraceBehind, m_TowardRay, m_Intensity;
        private SerializedDataParameter m_HiZSteps, m_Samples, m_TemporalWeight, m_TemporalScale;
        public override void OnEnable()
        {
            var o = new PropertyFetcher<ScreenSpaceIndirectDiffuse>(serializedObject);
            m_Enable = Unpack(o.Find(x => x.enable));
            m_DenoiseMode = Unpack(o.Find(x => x.DenoiseMode));
            m_TraceBehind = Unpack(o.Find(x => x.TraceBehind));
            m_TowardRay = Unpack(o.Find(x => x.TowardRay));
            m_Intensity = Unpack(o.Find(x => x.IntensityScale));
            SetQualityParameter(Unpack(o.Find(x => x.quality)));
            m_HiZSteps = Unpack(o.Find(x => x.NumSteps));
            m_Samples = Unpack(o.Find(x => x.Samples));
            m_TemporalWeight = Unpack(o.Find(x => x.TemporalWeight));
            m_TemporalScale = Unpack(o.Find(x => x.TemporalScale));
        }
        public override void OnInspectorGUI()
        {
            PropertyField(m_Enable);
            PropertyField(m_DenoiseMode);
            PropertyField(m_TraceBehind);
            PropertyField(m_TowardRay);
            PropertyField(m_Intensity);
            EditorGUILayout.LabelField("Quality", EditorStyles.boldLabel);
            DrawQuality();
            QualityField(m_HiZSteps, l => Preset(l).hiZSteps);
            QualityField(m_Samples, l => Preset(l).samples);
            QualityField(m_TemporalWeight, l => Preset(l).temporalWeight);
            QualityField(m_TemporalScale, l => Preset(l).temporalClampScale);
        }
        private static SSGISettings Preset(EQualityLevel level) => QualityPresets.Select(QualityPresets.SSGI, level);
        protected override void CopyPresetToCustom(EQualityLevel level)
        {
            SSGISettings preset = Preset(level);
            Set(m_HiZSteps, preset.hiZSteps);
            Set(m_Samples, preset.samples);
            Set(m_TemporalWeight, preset.temporalWeight);
            Set(m_TemporalScale, preset.temporalClampScale);
        }
    }

    [CustomEditor(typeof(ScreenSpaceAmbientOcclusion))]
    internal sealed class ScreenSpaceAmbientOcclusionEditor : InfinityQualityVolumeEditor
    {
        private SerializedDataParameter m_Enable, m_Rays, m_Steps, m_Power, m_Radius, m_Intensity, m_Sharpness, m_TemporalScale, m_TemporalWeight;
        public override void OnEnable()
        {
            var o = new PropertyFetcher<ScreenSpaceAmbientOcclusion>(serializedObject);
            m_Enable = Unpack(o.Find(x => x.enable));
            SetQualityParameter(Unpack(o.Find(x => x.quality)));
            m_Rays = Unpack(o.Find(x => x.NumRays));
            m_Steps = Unpack(o.Find(x => x.NumSteps));
            m_Power = Unpack(o.Find(x => x.Power));
            m_Radius = Unpack(o.Find(x => x.Radius));
            m_Intensity = Unpack(o.Find(x => x.Intensity));
            m_Sharpness = Unpack(o.Find(x => x.sharpness));
            m_TemporalScale = Unpack(o.Find(x => x.TemporalScale));
            m_TemporalWeight = Unpack(o.Find(x => x.TemporalWeight));
        }
        public override void OnInspectorGUI()
        {
            PropertyField(m_Enable);
            PropertyField(m_Power);
            PropertyField(m_Radius);
            PropertyField(m_Intensity);
            EditorGUILayout.LabelField("Quality", EditorStyles.boldLabel);
            DrawQuality();
            QualityField(m_Rays, l => Preset(l).numRays);
            QualityField(m_Steps, l => Preset(l).numSteps);
            QualityField(m_Sharpness, l => Preset(l).sharpness);
            QualityField(m_TemporalScale, l => Preset(l).temporalScale);
            QualityField(m_TemporalWeight, l => Preset(l).temporalWeight);
        }
        private static GTAOSettings Preset(EQualityLevel level) => QualityPresets.Select(QualityPresets.GTAO, level);
        protected override void CopyPresetToCustom(EQualityLevel level)
        {
            GTAOSettings preset = Preset(level);
            Set(m_Rays, preset.numRays);
            Set(m_Steps, preset.numSteps);
            Set(m_Sharpness, preset.sharpness);
            Set(m_TemporalScale, preset.temporalScale);
            Set(m_TemporalWeight, preset.temporalWeight);
        }
    }

    [CustomEditor(typeof(VolumetricFog))]
    internal sealed class VolumetricFogEditor : InfinityQualityVolumeEditor
    {
        private SerializedDataParameter m_Enable, m_Density, m_Height, m_Falloff, m_Albedo, m_Aniso, m_Ambient, m_Slices, m_Distance, m_Temporal;
        public override void OnEnable()
        {
            var o = new PropertyFetcher<VolumetricFog>(serializedObject);
            m_Enable = Unpack(o.Find(x => x.enable));
            SetQualityParameter(Unpack(o.Find(x => x.quality)));
            m_Density = Unpack(o.Find(x => x.Density));
            m_Height = Unpack(o.Find(x => x.Height));
            m_Falloff = Unpack(o.Find(x => x.HeightFalloff));
            m_Albedo = Unpack(o.Find(x => x.Albedo));
            m_Aniso = Unpack(o.Find(x => x.Anisotropy));
            m_Ambient = Unpack(o.Find(x => x.AmbientIntensity));
            m_Slices = Unpack(o.Find(x => x.DepthSlices));
            m_Distance = Unpack(o.Find(x => x.MaxDistance));
            m_Temporal = Unpack(o.Find(x => x.TemporalWeight));
        }
        public override void OnInspectorGUI()
        {
            PropertyField(m_Enable);
            PropertyField(m_Density);
            PropertyField(m_Height);
            PropertyField(m_Falloff);
            PropertyField(m_Albedo);
            PropertyField(m_Aniso);
            PropertyField(m_Ambient);
            PropertyField(m_Distance);
            EditorGUILayout.LabelField("Quality", EditorStyles.boldLabel);
            DrawQuality();
            QualityField(m_Slices, l => Preset(l).depthSlices);
            QualityField(m_Temporal, l => Preset(l).temporalWeight);
        }
        private static VolumetricFogSettings Preset(EQualityLevel level) => QualityPresets.Select(QualityPresets.VolumetricFog, level);
        protected override void CopyPresetToCustom(EQualityLevel level)
        {
            VolumetricFogSettings preset = Preset(level);
            Set(m_Slices, preset.depthSlices);
            Set(m_Temporal, preset.temporalWeight);
        }
    }

    [CustomEditor(typeof(VolumetricCloud))]
    internal sealed class VolumetricCloudEditor : InfinityQualityVolumeEditor
    {
        private SerializedDataParameter m_Enable, m_Bottom, m_Thickness, m_Density, m_Shape, m_Erosion, m_Aniso, m_Silver, m_Spread, m_Ambient, m_Primary, m_Light, m_Temporal;
        public override void OnEnable()
        {
            var o = new PropertyFetcher<VolumetricCloud>(serializedObject);
            m_Enable = Unpack(o.Find(x => x.enable));
            SetQualityParameter(Unpack(o.Find(x => x.quality)));
            m_Bottom = Unpack(o.Find(x => x.CloudLayerBottom));
            m_Thickness = Unpack(o.Find(x => x.CloudLayerThickness));
            m_Density = Unpack(o.Find(x => x.DensityMultiplier));
            m_Shape = Unpack(o.Find(x => x.ShapeFactor));
            m_Erosion = Unpack(o.Find(x => x.ErosionFactor));
            m_Aniso = Unpack(o.Find(x => x.Anisotropy));
            m_Silver = Unpack(o.Find(x => x.SilverIntensity));
            m_Spread = Unpack(o.Find(x => x.SilverSpread));
            m_Ambient = Unpack(o.Find(x => x.AmbientIntensity));
            m_Primary = Unpack(o.Find(x => x.NumPrimarySteps));
            m_Light = Unpack(o.Find(x => x.NumLightSteps));
            m_Temporal = Unpack(o.Find(x => x.TemporalWeight));
        }
        public override void OnInspectorGUI()
        {
            PropertyField(m_Enable);
            PropertyField(m_Bottom);
            PropertyField(m_Thickness);
            PropertyField(m_Density);
            PropertyField(m_Shape);
            PropertyField(m_Erosion);
            PropertyField(m_Aniso);
            PropertyField(m_Silver);
            PropertyField(m_Spread);
            PropertyField(m_Ambient);
            EditorGUILayout.LabelField("Quality", EditorStyles.boldLabel);
            DrawQuality();
            QualityField(m_Primary, l => Preset(l).numPrimarySteps);
            QualityField(m_Light, l => Preset(l).numLightSteps);
            QualityField(m_Temporal, l => Preset(l).temporalWeight);
        }
        private static VolumetricCloudSettings Preset(EQualityLevel level) => QualityPresets.Select(QualityPresets.VolumetricCloud, level);
        protected override void CopyPresetToCustom(EQualityLevel level)
        {
            VolumetricCloudSettings preset = Preset(level);
            Set(m_Primary, preset.numPrimarySteps);
            Set(m_Light, preset.numLightSteps);
            Set(m_Temporal, preset.temporalWeight);
        }
    }

    [CustomEditor(typeof(ContactShadow))]
    internal sealed class ContactShadowEditor : InfinityQualityVolumeEditor
    {
        private SerializedDataParameter m_Enable, m_Steps, m_SunSteps, m_Distance, m_Thickness, m_Intensity, m_Fade;
        public override void OnEnable()
        {
            var o = new PropertyFetcher<ContactShadow>(serializedObject);
            m_Enable = Unpack(o.Find(x => x.enable));
            SetQualityParameter(Unpack(o.Find(x => x.quality)));
            m_Steps = Unpack(o.Find(x => x.NumSteps));
            m_SunSteps = Unpack(o.Find(x => x.SunNumSteps));
            m_Distance = Unpack(o.Find(x => x.MaxDistance));
            m_Thickness = Unpack(o.Find(x => x.Thickness));
            m_Intensity = Unpack(o.Find(x => x.Intensity));
            m_Fade = Unpack(o.Find(x => x.FadeDistance));
        }
        public override void OnInspectorGUI()
        {
            PropertyField(m_Enable);
            PropertyField(m_Distance);
            PropertyField(m_Thickness);
            PropertyField(m_Intensity);
            PropertyField(m_Fade);
            EditorGUILayout.LabelField("Quality", EditorStyles.boldLabel);
            DrawQuality();
            QualityField(m_Steps, l => Preset(l).numSteps);
            QualityField(m_SunSteps, l => Preset(l).sunNumSteps);
        }
        private static ContactShadowSettings Preset(EQualityLevel level) => QualityPresets.Select(QualityPresets.ContactShadow, level);
        protected override void CopyPresetToCustom(EQualityLevel level)
        {
            ContactShadowSettings preset = Preset(level);
            Set(m_Steps, preset.numSteps);
            Set(m_SunSteps, preset.sunNumSteps);
        }
    }
}
