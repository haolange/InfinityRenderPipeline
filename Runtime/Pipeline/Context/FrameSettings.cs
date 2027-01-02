using System;
using UnityEngine;

namespace InfinityTech.Rendering.Pipeline
{
    // Per-camera feature switches (HDRP-style Frame Settings). A disabled setting keeps its features from being requested
    // for that camera even when their Volume is active. They do not turn on anything a Volume or the scene does not ask
    // for, and the required producers (depth, GBuffer, lighting, TAA, display) are not frame settings.
    public enum EFrameSetting
    {
        Decals,
        AmbientOcclusion,
        RayTracedAmbientOcclusion,
        ContactShadows,
        ScreenSpaceReflection,
        ScreenSpaceGlobalIllumination,
        VolumetricFog,
        VolumetricClouds,
        ReflectionProbes,
        LightCookies,
        AnalyticShadow,
        HalfResolutionTransparency,
    }

    public enum EFrameSettingSource
    {
        AssetDefault,
        ReflectionDefault,
        PreviewDefault,
        CameraOverride,
    }

    // Stored as a disabled mask so the zero value (and data saved before a setting existed) means enabled.
    [Serializable]
    public struct FrameSettings
    {
        [SerializeField]
        private uint m_Disabled;

        public static FrameSettings AllEnabled => default;

        // Reflection probe captures skip the screen-space and per-light effects whose cost buys little in a probe face.
        public static FrameSettings ReflectionDefaults
        {
            get
            {
                FrameSettings settings = default;
                settings.SetEnabled(EFrameSetting.AmbientOcclusion, false);
                settings.SetEnabled(EFrameSetting.RayTracedAmbientOcclusion, false);
                settings.SetEnabled(EFrameSetting.HalfResolutionTransparency, false);
                settings.SetEnabled(EFrameSetting.ContactShadows, false);
                settings.SetEnabled(EFrameSetting.ScreenSpaceReflection, false);
                settings.SetEnabled(EFrameSetting.ScreenSpaceGlobalIllumination, false);
                return settings;
            }
        }

        public static FrameSettings PreviewDefaults
        {
            get
            {
                FrameSettings settings = default;
                settings.SetEnabled(EFrameSetting.Decals, false);
                settings.SetEnabled(EFrameSetting.AmbientOcclusion, false);
                settings.SetEnabled(EFrameSetting.RayTracedAmbientOcclusion, false);
                settings.SetEnabled(EFrameSetting.HalfResolutionTransparency, false);
                settings.SetEnabled(EFrameSetting.ContactShadows, false);
                settings.SetEnabled(EFrameSetting.ScreenSpaceReflection, false);
                settings.SetEnabled(EFrameSetting.ScreenSpaceGlobalIllumination, false);
                settings.SetEnabled(EFrameSetting.VolumetricFog, false);
                settings.SetEnabled(EFrameSetting.VolumetricClouds, false);
                settings.SetEnabled(EFrameSetting.ReflectionProbes, false);
                settings.SetEnabled(EFrameSetting.LightCookies, false);
                settings.SetEnabled(EFrameSetting.AnalyticShadow, false);
                return settings;
            }
        }

        public bool IsEnabled(EFrameSetting setting) => (m_Disabled & Bit(setting)) == 0;

        public void SetEnabled(EFrameSetting setting, bool enabled)
        {
            if (enabled)
            {
                m_Disabled &= ~Bit(setting);
            }
            else
            {
                m_Disabled |= Bit(setting);
            }
        }

        internal static uint Bit(EFrameSetting setting) => 1u << (int)setting;
    }

    // Camera overrides: only the settings marked overridden replace the baseline.
    [Serializable]
    public struct FrameSettingsOverride
    {
        [SerializeField]
        private uint m_Overridden;

        [SerializeField]
        private FrameSettings m_Values;

        public bool IsOverridden(EFrameSetting setting) => (m_Overridden & FrameSettings.Bit(setting)) != 0;

        public bool GetValue(EFrameSetting setting) => m_Values.IsEnabled(setting);

        public void SetOverride(EFrameSetting setting, bool overridden, bool enabled)
        {
            if (overridden)
            {
                m_Overridden |= FrameSettings.Bit(setting);
            }
            else
            {
                m_Overridden &= ~FrameSettings.Bit(setting);
            }
            m_Values.SetEnabled(setting, enabled);
        }

        public FrameSettings Apply(FrameSettings baseline)
        {
            foreach (EFrameSetting setting in FrameSettingsUtility.All)
            {
                if (IsOverridden(setting))
                    baseline.SetEnabled(setting, GetValue(setting));
            }
            return baseline;
        }
    }

    // Effective settings of one camera and where each value came from.
    public struct ResolvedFrameSettings
    {
        public FrameSettings settings;
        public EFrameSettingSource baseline;
        public FrameSettingsOverride cameraOverride;
        public bool hasCameraOverride;

        public bool IsEnabled(EFrameSetting setting) => settings.IsEnabled(setting);

        public EFrameSettingSource SourceOf(EFrameSetting setting) =>
            hasCameraOverride && cameraOverride.IsOverridden(setting) ? EFrameSettingSource.CameraOverride : baseline;
    }

    public static class FrameSettingsUtility
    {
        public static readonly EFrameSetting[] All = (EFrameSetting[])Enum.GetValues(typeof(EFrameSetting));

        // Baseline: the RP Asset's camera defaults, its reflection-probe defaults for probe captures, or minimal
        // PreviewDefaults for previews; then the camera's overrides (InfinityAdditionalCameraData.frameSettings) when it has any.
        public static ResolvedFrameSettings Resolve(in FrameSettings cameraDefaults, in FrameSettings reflectionDefaults, ECameraRenderClass renderClass,
            bool hasCameraOverride, in FrameSettingsOverride cameraOverride)
        {
            FrameSettings baseline;
            EFrameSettingSource source;
            switch (renderClass)
            {
                case ECameraRenderClass.Preview:
                    baseline = FrameSettings.PreviewDefaults;
                    source = EFrameSettingSource.PreviewDefault;
                    break;
                case ECameraRenderClass.Capture:
                    baseline = reflectionDefaults;
                    source = EFrameSettingSource.ReflectionDefault;
                    break;
                default:
                    baseline = cameraDefaults;
                    source = EFrameSettingSource.AssetDefault;
                    break;
            }
            return new ResolvedFrameSettings
            {
                settings = hasCameraOverride ? cameraOverride.Apply(baseline) : baseline,
                baseline = source,
                cameraOverride = cameraOverride,
                hasCameraOverride = hasCameraOverride,
            };
        }
    }
}
