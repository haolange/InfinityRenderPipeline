using UnityEngine;
using UnityEngine.Rendering;
using UnityEditor;
using InfinityTech.Rendering;
using InfinityTech.Rendering.Editor;
using InfinityTech.Rendering.LightPipeline;
using InfinityTech.Rendering.Temporal;

namespace InfinityTech.Rendering.Pipeline.Editor
{
    [CanEditMultipleObjects]
    [CustomEditor(typeof(InfinityRenderPipelineAsset))]
    public class InfinityRenderPipelineAssetEditor : UnityEditor.Editor
    {
        private const string FoldoutPrefix = "InfinityRP.Asset.Foldout.";

        internal static double EstimateShadowAtlasMiB(int cascadeTileResolution, int localWidth, int localHeight, int cachedWidth)
        {
            // CascadeShadowPass allocates four tiles: the physical atlas has twice the configured resolution on each axis.
            double cascadeAtlas = 2.0 * Mathf.Max(0, cascadeTileResolution);
            ShadowAllocator.ResolveLocalAtlasSize(localWidth, localHeight, out int width, out int height);
            return (cascadeAtlas * cascadeAtlas + (double)width * height + (double)Mathf.Max(0, cachedWidth) * height)
                * 4.0 / (1024.0 * 1024.0);
        }

        private static readonly int[] s_ShadowResolutionValues = { 512, 1024, 2048, 4096 };
        private static readonly GUIContent[] s_ShadowResolutionLabels =
        {
            new GUIContent("512 px"), new GUIContent("1024 px"), new GUIContent("2048 px"), new GUIContent("4096 px")
        };

        private static readonly int[] s_LocalShadowAtlasValues = { 512, 1024, 2048, 4096, 8192 };
        private static readonly GUIContent[] s_LocalShadowAtlasLabels =
        {
            new GUIContent("512 px"), new GUIContent("1024 px"), new GUIContent("2048 px"), new GUIContent("4096 px"), new GUIContent("8192 px")
        };
        private static readonly int[] s_LocalShadowHeightValues = { 0, 512, 1024, 2048, 4096, 8192 };
        private static readonly GUIContent[] s_LocalShadowHeightLabels =
        {
            new GUIContent("Same As Width"), new GUIContent("512 px"), new GUIContent("1024 px"), new GUIContent("2048 px"), new GUIContent("4096 px"), new GUIContent("8192 px")
        };
        private static readonly int[] s_CachedShadowWidthValues = { 0, 1024, 2048, 4096, 8192 };
        private static readonly GUIContent[] s_CachedShadowWidthLabels =
        {
            new GUIContent("Disabled"), new GUIContent("1024 px"), new GUIContent("2048 px"), new GUIContent("4096 px"), new GUIContent("8192 px")
        };

        private static readonly int[] s_CookieAtlasValues = { 0, 256, 512, 1024, 2048, 4096 };
        private static readonly GUIContent[] s_CookieAtlasLabels =
        {
            new GUIContent("Disabled"), new GUIContent("256 px"), new GUIContent("512 px"), new GUIContent("1024 px"), new GUIContent("2048 px"), new GUIContent("4096 px")
        };

        private static readonly int[] s_CookieMaxSizeValues = { 64, 128, 256, 512, 1024 };
        private static readonly GUIContent[] s_CookieMaxSizeLabels =
        {
            new GUIContent("64 px"), new GUIContent("128 px"), new GUIContent("256 px"), new GUIContent("512 px"), new GUIContent("1024 px")
        };

        private static readonly int[] s_DecalTextureResolutionValues = { 0, 128, 256, 512, 1024, 2048 };
        private static readonly GUIContent[] s_DecalTextureResolutionLabels =
        {
            new GUIContent("Disabled"), new GUIContent("128 px"), new GUIContent("256 px"), new GUIContent("512 px"), new GUIContent("1024 px"), new GUIContent("2048 px")
        };
        private static readonly int[] s_ReflectionProbeResolutionValues = { 0, 32, 64, 128, 256, 512, 1024 };
        private static readonly GUIContent[] s_ReflectionProbeResolutionLabels =
        {
            new GUIContent("Disabled"), new GUIContent("32 px"), new GUIContent("64 px"), new GUIContent("128 px"), new GUIContent("256 px"), new GUIContent("512 px"), new GUIContent("1024 px")
        };

        private SerializedProperty m_RayTrace;
        private SerializedProperty m_SRPBatch;
        private SerializedProperty m_GPUInstance;
        private SerializedProperty m_MeshBackendPolicy;
        private SerializedProperty m_QualityVolumeProfile;
        private SerializedProperty m_AtmosphericalProfile;
        private SerializedProperty m_DiffusionProfiles;
        private SerializedProperty m_OutputMode;
        private SerializedProperty m_HDREncoding;
        private SerializedProperty m_CascadeShadowMapResolution;
        private SerializedProperty m_LocalShadowMapResolution;
        private SerializedProperty m_LocalShadowMapHeight;
        private SerializedProperty m_ShadowDistance;
        private SerializedProperty m_CascadeSplitRatios;
        private SerializedProperty m_MaxShadowedLocalLights;
        private SerializedProperty m_CascadeCount;
        private SerializedProperty m_CachedShadowAtlasWidth;
        private SerializedProperty m_CookieAtlasResolution;
        private SerializedProperty m_LightProbeSystem;
        private SerializedProperty m_GlobalIllumination;
        private SerializedProperty m_ReflectionProbeResolution;
        private SerializedProperty m_MaxReflectionProbes;
        private SerializedProperty m_DecalTextureResolution;
        private SerializedProperty m_DecalTextureSlots;
        private SerializedProperty m_ProbeVolumeMemoryBudget;
        private SerializedProperty m_ProbeVolumeBlendingMemoryBudget;
        private SerializedProperty m_ProbeVolumeSHBands;
        private SerializedProperty m_ProbeVolumeGPUStreaming;
        private SerializedProperty m_ProbeVolumeDiskStreaming;
        private SerializedProperty m_ProbeVolumeScenarios;
        private SerializedProperty m_ProbeVolumeScenarioBlending;
        private SerializedProperty m_CookieMaxSize;
        private SerializedProperty m_CascadeBlendWidth;
        private SerializedProperty m_ShadowFilterQuality;
        private SerializedProperty m_CustomShadowFilter;
        private SerializedProperty m_DefaultShader;
        private SerializedProperty m_DefaultMaterial;
        private SerializedProperty m_DefaultParticleMaterial;
        private SerializedProperty m_DefaultLineMaterial;
        private SerializedProperty m_DefaultTerrainMaterial;
        private SerializedProperty m_Default2DMaterial;
        private SerializedProperty m_DepthStencilFormat;
        private SerializedProperty m_EnableRenderingLayers;
        private SerializedProperty m_EnableAnalyticShadow;
        private SerializedProperty m_EnableAnalyticIndirectOcclusion;
        private SerializedProperty m_EnableAnalyticDirectShadow;
        private SerializedProperty m_TemporalBackend;
        private SerializedProperty m_TemporalMode;
        private SerializedProperty m_TemporalQuality;
        private SerializedProperty m_TemporalSharpness;
        private bool m_ShowEffectiveConfiguration;

        private void OnEnable()
        {
            m_RayTrace = serializedObject.FindProperty("enableRayTrace");
            m_SRPBatch = serializedObject.FindProperty("enableSRPBatch");
            m_GPUInstance = serializedObject.FindProperty("enableInstanceBatch");
            m_MeshBackendPolicy = serializedObject.FindProperty("meshBackendPolicy");
            m_QualityVolumeProfile = serializedObject.FindProperty("m_QualityVolumeProfile");
            m_AtmosphericalProfile = serializedObject.FindProperty("atmosphericalProfile");
            m_DiffusionProfiles = serializedObject.FindProperty("diffusionProfiles");
            m_OutputMode = serializedObject.FindProperty("outputMode");
            m_HDREncoding = serializedObject.FindProperty("hdrEncoding");
            m_CascadeShadowMapResolution = serializedObject.FindProperty("cascadeShadowMapResolution");
            m_LocalShadowMapResolution = serializedObject.FindProperty("localShadowMapResolution");
            m_LocalShadowMapHeight = serializedObject.FindProperty("localShadowMapHeight");
            m_ShadowDistance = serializedObject.FindProperty("shadowDistance");
            m_CascadeSplitRatios = serializedObject.FindProperty("cascadeSplitRatios");
            m_MaxShadowedLocalLights = serializedObject.FindProperty("maxShadowedLocalLights");
            m_CascadeCount = serializedObject.FindProperty("cascadeCount");
            m_CachedShadowAtlasWidth = serializedObject.FindProperty("cachedShadowAtlasWidth");
            m_CookieAtlasResolution = serializedObject.FindProperty("cookieAtlasResolution");
            m_LightProbeSystem = serializedObject.FindProperty("lightProbeSystem");
            m_GlobalIllumination = serializedObject.FindProperty("m_GlobalIllumination");
            m_ReflectionProbeResolution = serializedObject.FindProperty("reflectionProbeResolution");
            m_MaxReflectionProbes = serializedObject.FindProperty("maxReflectionProbes");
            m_DecalTextureResolution = serializedObject.FindProperty("decalTextureResolution");
            m_DecalTextureSlots = serializedObject.FindProperty("decalTextureSlots");
            m_ProbeVolumeMemoryBudget = serializedObject.FindProperty("probeVolumeMemoryBudget");
            m_ProbeVolumeBlendingMemoryBudget = serializedObject.FindProperty("probeVolumeBlendingMemoryBudget");
            m_ProbeVolumeSHBands = serializedObject.FindProperty("probeVolumeSHBands");
            m_ProbeVolumeGPUStreaming = serializedObject.FindProperty("supportProbeVolumeGPUStreaming");
            m_ProbeVolumeDiskStreaming = serializedObject.FindProperty("supportProbeVolumeDiskStreaming");
            m_ProbeVolumeScenarios = serializedObject.FindProperty("supportProbeVolumeScenarios");
            m_ProbeVolumeScenarioBlending = serializedObject.FindProperty("supportProbeVolumeScenarioBlending");
            m_CookieMaxSize = serializedObject.FindProperty("cookieMaxSize");
            m_CascadeBlendWidth = serializedObject.FindProperty("cascadeBlendWidth");
            m_ShadowFilterQuality = serializedObject.FindProperty("shadowFilterQuality");
            m_CustomShadowFilter = serializedObject.FindProperty("customShadowFilter");
            m_DefaultShader = serializedObject.FindProperty("m_DefaultShader");
            m_DefaultMaterial = serializedObject.FindProperty("m_DefaultMaterial");
            m_DefaultParticleMaterial = serializedObject.FindProperty("m_DefaultParticleMaterial");
            m_DefaultLineMaterial = serializedObject.FindProperty("m_DefaultLineMaterial");
            m_DefaultTerrainMaterial = serializedObject.FindProperty("m_DefaultTerrainMaterial");
            m_Default2DMaterial = serializedObject.FindProperty("m_Default2DMaterial");
            m_DepthStencilFormat = serializedObject.FindProperty("m_DepthStencilFormat");
            m_EnableRenderingLayers = serializedObject.FindProperty("m_EnableRenderingLayers");
            m_EnableAnalyticShadow = serializedObject.FindProperty("m_EnableAnalyticShadow");
            m_EnableAnalyticIndirectOcclusion = serializedObject.FindProperty("m_EnableAnalyticIndirectOcclusion");
            m_EnableAnalyticDirectShadow = serializedObject.FindProperty("m_EnableAnalyticDirectShadow");
            m_TemporalBackend = serializedObject.FindProperty("m_TemporalBackend");
            m_TemporalMode = serializedObject.FindProperty("m_TemporalMode");
            m_TemporalQuality = serializedObject.FindProperty("m_TemporalQuality");
            m_TemporalSharpness = serializedObject.FindProperty("m_TemporalSharpness");
        }

        private static void DrawResolvedField(SerializedProperty property, GUIContent label, in ConfigFieldState state,
            bool allowEditWhenUnsupported = true, System.Enum lockedValue = null)
        {
            string tooltip = string.IsNullOrEmpty(state.reason) ? label.tooltip : $"{label.tooltip}\n[{state.status}] {state.reason}";
            var resolvedLabel = new GUIContent(label.text, tooltip);
            bool disabled = state.status == EConfigStatus.Inactive
                || state.status == EConfigStatus.Required
                || (!allowEditWhenUnsupported && state.status == EConfigStatus.Unsupported);

            using (new EditorGUI.DisabledScope(disabled))
            {
                if (lockedValue != null && state.status == EConfigStatus.Required)
                    EditorGUILayout.EnumPopup(resolvedLabel, lockedValue);
                else
                    EditorGUILayout.PropertyField(property, resolvedLabel);
            }

            switch (state.status)
            {
                case EConfigStatus.Conflict:
                    EditorGUILayout.HelpBox(state.reason, MessageType.Error);
                    break;
                case EConfigStatus.Unsupported:
                case EConfigStatus.Required:
                case EConfigStatus.PlatformOverride:
                    EditorGUILayout.HelpBox(state.reason, MessageType.Warning);
                    break;
                case EConfigStatus.Inactive:
                    EditorGUILayout.HelpBox(state.reason, MessageType.Info);
                    break;
            }
        }

        private static void DrawStatusLine(string label, in ConfigFieldState state)
        {
            MessageType type = state.status == EConfigStatus.Conflict ? MessageType.Error
                : (state.status == EConfigStatus.Unsupported || state.status == EConfigStatus.Required || state.status == EConfigStatus.PlatformOverride)
                    ? MessageType.Warning
                    : MessageType.Info;
            string msg = string.IsNullOrEmpty(state.reason) ? $"{label}: {state.status}" : $"{label} [{state.status}]: {state.reason}";
            EditorGUILayout.HelpBox(msg, type);
        }

        // Filter quality follows the Quality preset pattern: Low..Ultra show the hardcoded preset read-only, Custom edits
        // the asset's own copy.
        private void DrawShadowFilter()
        {
            EditorGUILayout.PropertyField(m_ShadowFilterQuality, new GUIContent("Shadow Filter Quality", "Low..Ultra select QualityPresets.ShadowFilter; Custom uses the values below."));
            EQualityLevel level = (EQualityLevel)m_ShadowFilterQuality.enumValueIndex;
            ++EditorGUI.indentLevel;
            if (level == EQualityLevel.Custom || m_ShadowFilterQuality.hasMultipleDifferentValues)
            {
                foreach (SerializedProperty child in ChildProperties(m_CustomShadowFilter))
                    EditorGUILayout.PropertyField(child);
            }
            else
            {
                ShadowFilterSettings preset = QualityPresets.Select(QualityPresets.ShadowFilter, level);
                using (new EditorGUI.DisabledScope(true))
                {
                    EditorGUILayout.IntField("Pcf Radius", preset.pcfRadius);
                    EditorGUILayout.IntField("Pcss Blocker Samples", preset.pcssBlockerSamples);
                    EditorGUILayout.IntField("Pcss Filter Samples", preset.pcssFilterSamples);
                    EditorGUILayout.FloatField("Pcss Max Penumbra", preset.pcssMaxPenumbra);
                    EditorGUILayout.FloatField("Evsm Exponent", preset.evsmExponent);
                    EditorGUILayout.FloatField("Light Bleeding Reduction", preset.lightBleedingReduction);
                    EditorGUILayout.IntField("Moment Blur Radius", preset.momentBlurRadius);
                }
                if (GUILayout.Button("Copy Preset To Custom"))
                {
                    m_CustomShadowFilter.boxedValue = preset;
                    m_ShadowFilterQuality.intValue = (int)EQualityLevel.Custom;
                    serializedObject.ApplyModifiedProperties();
                }
            }
            --EditorGUI.indentLevel;
        }

        private static System.Collections.Generic.IEnumerable<SerializedProperty> ChildProperties(SerializedProperty parent)
        {
            SerializedProperty iterator = parent.Copy();
            SerializedProperty end = parent.GetEndProperty();
            bool enterChildren = true;
            while (iterator.NextVisible(enterChildren) && !SerializedProperty.EqualContents(iterator, end))
            {
                enterChildren = false;
                yield return iterator.Copy();
            }
        }

        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            var pipelineAsset = (InfinityRenderPipelineAsset)target;
            TemporalReconstructionSystem temporalSystem = InfinityRenderPipelineResources.ResolveEditorTemporalPlanner();
            EffectivePipelineConfiguration resolvedConfig = pipelineAsset.ResolveSettings(temporalSystem).config;

            // 1. Rendering
            if (InfinityInspectorGUI.BeginFoldout(FoldoutPrefix + "Rendering", "Rendering"))
            {
                EditorGUILayout.PropertyField(m_SRPBatch, new GUIContent("SRP Batcher"));
                EditorGUILayout.PropertyField(m_MeshBackendPolicy);
                EditorGUILayout.PropertyField(m_GPUInstance, new GUIContent("GPU Instancing"));
                EditorGUILayout.PropertyField(m_RayTrace, new GUIContent("Unified Ray Tracing"));
                EditorGUILayout.PropertyField(m_QualityVolumeProfile, new GUIContent("Quality Volume Profile"));
                EditorGUILayout.PropertyField(m_OutputMode, new GUIContent("Output Mode"));
                EditorGUILayout.PropertyField(m_HDREncoding, new GUIContent("HDR Encoding"));
            }
            InfinityInspectorGUI.EndFoldout();

            // 2. Surface & Attachments
            if (InfinityInspectorGUI.BeginFoldout(FoldoutPrefix + "SurfaceAttachments", "Surface & Attachments"))
            {
                DrawStatusLine("Opaque Color Path", resolvedConfig.colorPathState);
                DrawResolvedField(m_DepthStencilFormat, new GUIContent("Depth Stencil Format", "Main camera depth buffer. The stencil holds the object-motion, deferred and subsurface admission bits."), resolvedConfig.depthStencilState);
                DrawResolvedField(m_EnableRenderingLayers, new GUIContent("Rendering Layers", "Writes the object's four light channels into the sideband so lights, clustered decals and analytic occluders filter per pixel."), ConfigFieldState.Supported);

                ++EditorGUI.indentLevel;
                m_ShowEffectiveConfiguration = EditorGUILayout.Foldout(m_ShowEffectiveConfiguration, "Effective Configuration", true);
                if (m_ShowEffectiveConfiguration)
                {
                    ++EditorGUI.indentLevel;
                    using (new EditorGUI.DisabledScope(true))
                    {
                        EditorGUILayout.TextField("GBuffer A / B", $"{EffectivePipelineConfiguration.GBufferAFormat} / {EffectivePipelineConfiguration.GBufferBFormat}");
                        EditorGUILayout.TextField("Scene Color", EffectivePipelineConfiguration.SceneColorFormat.ToString());
                        EditorGUILayout.TextField("Sideband", EffectivePipelineConfiguration.SidebandFormat + " (allocated on demand)");
                        EditorGUILayout.TextField("Geometry Color", $"{resolvedConfig.geometryColorBitsPerPixel} bit");
                        EditorGUILayout.TextField("Motion", EffectivePipelineConfiguration.MotionFormat.ToString());
                        EditorGUILayout.TextField("Depth Stencil", resolvedConfig.depthStencilFormat.ToString());
                    }
                    string trcSummary = resolvedConfig.effectiveTemporalBackend == ETemporalBackend.None
                        ? "Effective TRC  Off"
                        : $"Effective TRC  {resolvedConfig.effectiveTemporalBackend} ({resolvedConfig.effectiveTemporalMode}, {resolvedConfig.effectiveRenderScale:0.00}x, MipBias {resolvedConfig.effectiveTemporalMipBias:0.00})";
                    if (resolvedConfig.hasTemporalFallback)
                    {
                        trcSummary += $" [Fallback from {resolvedConfig.requestedTemporalBackend}]";
                    }
                    GUILayout.Label(trcSummary, EditorStyles.wordWrappedLabel);
                    --EditorGUI.indentLevel;
                }
                --EditorGUI.indentLevel;
            }
            InfinityInspectorGUI.EndFoldout();

            // 3. Lighting & Shadows
            if (InfinityInspectorGUI.BeginFoldout(FoldoutPrefix + "Lighting", "Lighting & Shadows"))
            {
                InfinityInspectorGUI.DrawSectionSubheader("Atmosphere & Subsurface");
                EditorGUILayout.PropertyField(m_AtmosphericalProfile, new GUIContent("Atmospherical Profile"));
                EditorGUILayout.PropertyField(m_DiffusionProfiles, new GUIContent("Diffusion Profiles", "Skin materials pick a profile by index 0..14; at most 15 profiles fit the sideband."), true);
                DrawStatusLine("Subsurface Scattering", resolvedConfig.subsurfaceState);
                if (!m_DiffusionProfiles.hasMultipleDifferentValues)
                {
                    for (int i = 0; i < m_DiffusionProfiles.arraySize; ++i)
                    {
                        if (m_DiffusionProfiles.GetArrayElementAtIndex(i).objectReferenceValue == null)
                            EditorGUILayout.HelpBox("Diffusion profile slot " + i + " is empty.", MessageType.Warning);
                    }
                }

                InfinityInspectorGUI.DrawSectionSubheader("Directional Shadows");
                InfinityInspectorGUI.DrawPowerOfTwoResolutionPopup(m_CascadeShadowMapResolution,
                    new GUIContent("Cascade Shadow Map Resolution", "Resolution of each directional cascade tile; the atlas is 2x2 (D32F)."),
                    s_ShadowResolutionValues, s_ShadowResolutionLabels);
                InfinityInspectorGUI.DrawFloatFieldWithUnit(m_ShadowDistance,
                    new GUIContent("Shadow Distance", "Directional shadows end here, and local lights without their own Shadow Distance fade out by it (meters). 0 turns realtime shadows off."), "m", 0.0f);
                EditorGUILayout.PropertyField(m_CascadeCount, new GUIContent("Cascade Count", "Directional shadow cascades (1-4)."));
                EditorGUILayout.LabelField(new GUIContent("Cascade Splits", "Split positions as fractions of Shadow Distance; drag handles or edit ratios directly."));
                InfinityInspectorGUI.DrawCascadeSplitBar(m_CascadeSplitRatios, m_CascadeCount.intValue, m_ShadowDistance.floatValue, ShadowAllocator.DefaultCascadeRatios);
                InfinityInspectorGUI.DrawPercentSlider(m_CascadeBlendWidth,
                    new GUIContent("Cascade Blend Width", "Fraction of each cascade's depth range blended into the next cascade."), 0.0f, 0.5f);

                InfinityInspectorGUI.DrawSectionSubheader("Local Shadows & Caching");
                InfinityInspectorGUI.DrawPowerOfTwoResolutionPopup(m_LocalShadowMapResolution,
                    new GUIContent("Local Shadow Atlas Width", "Width of the per-frame local shadow atlas (D32F)."),
                    s_LocalShadowAtlasValues, s_LocalShadowAtlasLabels);
                InfinityInspectorGUI.DrawPowerOfTwoResolutionPopup(m_LocalShadowMapHeight,
                    new GUIContent("Local Shadow Atlas Height", "Height of the per-frame local shadow atlas. Tile tiers follow the shorter side, so 8192 x 4096 holds twice the tiles of 4096 x 4096 at the same tiers, for half the memory of 8192 x 8192."),
                    s_LocalShadowHeightValues, s_LocalShadowHeightLabels);
                EditorGUILayout.PropertyField(m_MaxShadowedLocalLights, new GUIContent("Max Shadowed Local Lights"));
                InfinityInspectorGUI.DrawPowerOfTwoResolutionPopup(m_CachedShadowAtlasWidth,
                    new GUIContent("Cached Shadow Atlas Width", "Atlas for local lights whose Shadow Update Mode is OnEnable or OnDemand; height equals Local Shadow Atlas Height."),
                    s_CachedShadowWidthValues, s_CachedShadowWidthLabels);

                if (!m_CascadeShadowMapResolution.hasMultipleDifferentValues && !m_LocalShadowMapResolution.hasMultipleDifferentValues
                    && !m_LocalShadowMapHeight.hasMultipleDifferentValues && !m_CachedShadowAtlasWidth.hasMultipleDifferentValues)
                {
                    double shadowMiB = EstimateShadowAtlasMiB(m_CascadeShadowMapResolution.intValue,
                        m_LocalShadowMapResolution.intValue, m_LocalShadowMapHeight.intValue, m_CachedShadowAtlasWidth.intValue);
                    InfinityInspectorGUI.DrawMemoryReadout("Estimated Shadow Atlas VRAM", shadowMiB, "D32F");
                }

                InfinityInspectorGUI.DrawSectionSubheader("Shadow Filtering");
                DrawShadowFilter();

                InfinityInspectorGUI.DrawSectionSubheader("Cookies & IES");
                InfinityInspectorGUI.DrawPowerOfTwoResolutionPopup(m_CookieAtlasResolution,
                    new GUIContent("Cookie Atlas Resolution", "Power-of-two atlas for light cookies and IES profiles (RGBA8 with mips). 0 disables cookies."),
                    s_CookieAtlasValues, s_CookieAtlasLabels);
                InfinityInspectorGUI.DrawPowerOfTwoResolutionPopup(m_CookieMaxSize,
                    new GUIContent("Cookie Max Size", "Largest atlas block of one cookie; larger textures are minified."),
                    s_CookieMaxSizeValues, s_CookieMaxSizeLabels);
                if (!m_CookieAtlasResolution.hasMultipleDifferentValues)
                {
                    double cookieRes = Mathf.Max(0, m_CookieAtlasResolution.intValue);
                    double cookieMiB = cookieRes * cookieRes * 4.0 * (4.0 / 3.0) / (1024.0 * 1024.0);
                    InfinityInspectorGUI.DrawMemoryReadout("Estimated Cookie Atlas VRAM", cookieMiB, cookieRes > 0 ? "RGBA8 + Mips" : "Disabled");
                }

                InfinityInspectorGUI.DrawSectionSubheader("Light Probes");
                EditorGUILayout.PropertyField(m_LightProbeSystem, new GUIContent("Light Probe System", "Light Probe Groups (with Light Probe Proxy Volumes), Adaptive Probe Volumes, or the pipeline's runtime Global Illumination volumes. Changing it recreates the pipeline."));
                if (m_LightProbeSystem.enumValueIndex == (int)ELightProbeSystem.GlobalIllumination || m_LightProbeSystem.hasMultipleDifferentValues)
                {
                    ++EditorGUI.indentLevel;
                    EditorGUILayout.PropertyField(m_GlobalIllumination, new GUIContent("Global Illumination"), true);
                    --EditorGUI.indentLevel;
                }
                if (m_LightProbeSystem.enumValueIndex == (int)ELightProbeSystem.ProbeVolumes || m_LightProbeSystem.hasMultipleDifferentValues)
                {
                    ++EditorGUI.indentLevel;
                    EditorGUILayout.PropertyField(m_ProbeVolumeSHBands, new GUIContent("SH Bands"));
                    EditorGUILayout.PropertyField(m_ProbeVolumeMemoryBudget, new GUIContent("Memory Budget"));
                    EditorGUILayout.PropertyField(m_ProbeVolumeGPUStreaming, new GUIContent("GPU Streaming"));
                    EditorGUILayout.PropertyField(m_ProbeVolumeDiskStreaming, new GUIContent("Disk Streaming"));
                    EditorGUILayout.PropertyField(m_ProbeVolumeScenarios, new GUIContent("Lighting Scenarios"));
                    using (new EditorGUI.DisabledScope(!m_ProbeVolumeScenarios.boolValue))
                    {
                        EditorGUILayout.PropertyField(m_ProbeVolumeScenarioBlending, new GUIContent("Scenario Blending"));
                        EditorGUILayout.PropertyField(m_ProbeVolumeBlendingMemoryBudget, new GUIContent("Blending Memory Budget"));
                    }
                    --EditorGUI.indentLevel;
                }
            }
            InfinityInspectorGUI.EndFoldout();

            // 4. Reflection
            if (InfinityInspectorGUI.BeginFoldout(FoldoutPrefix + "Reflection", "Reflection"))
            {
                InfinityInspectorGUI.DrawPowerOfTwoResolutionPopup(m_ReflectionProbeResolution,
                    new GUIContent("Reflection Probe Resolution", "Face size of each probe in the probe atlas (GGX-prefiltered mips). 0 disables probes."),
                    s_ReflectionProbeResolutionValues, s_ReflectionProbeResolutionLabels);
                EditorGUILayout.PropertyField(m_MaxReflectionProbes, new GUIContent("Max Reflection Probes", "Probe slots in the atlas (6 slices each, up to 340)."));
                if (!m_ReflectionProbeResolution.hasMultipleDifferentValues && !m_MaxReflectionProbes.hasMultipleDifferentValues)
                {
                    double probeRes = Mathf.Max(0, m_ReflectionProbeResolution.intValue);
                    int probeSlots = Mathf.Max(0, m_MaxReflectionProbes.intValue);
                    double probeMiB = probeRes * probeRes * 8.0 * 6.0 * probeSlots * (4.0 / 3.0) / (1024.0 * 1024.0);
                    InfinityInspectorGUI.DrawMemoryReadout("Estimated Probe Atlas VRAM", probeMiB,
                        probeRes > 0 && probeSlots > 0 ? $"{probeSlots * 6} slices, RGBA16F + Mips" : "Disabled");
                }
                DrawStatusLine("Clustered Reflection Atlas", resolvedConfig.reflectionState);
                EditorGUILayout.HelpBox("Dual execution active: Spatially Indexed Reflection Probes (Box / OrientedBox / Sphere) + Raster Reflection Volumes compose into specular IBL before Sky.", MessageType.None);
            }
            InfinityInspectorGUI.EndFoldout();

            // 5. Decal
            if (InfinityInspectorGUI.BeginFoldout(FoldoutPrefix + "Decal", "Decal"))
            {
                EditorGUILayout.HelpBox("Paths execute in order: DBuffer -> Direct GBuffer -> Clustered Decals (priority by drawOrder; clustered decals filter by light channel).", MessageType.None);
                InfinityInspectorGUI.DrawSectionSubheader("Clustered Decal Maps");
                InfinityInspectorGUI.DrawPowerOfTwoResolutionPopup(m_DecalTextureResolution,
                    new GUIContent("Map Resolution", "Slice size of the clustered decal texture arrays (base color, normal, mask; full mips). 0 disables clustered decal maps: a clustered decal with a map then draws nothing."),
                    s_DecalTextureResolutionValues, s_DecalTextureResolutionLabels);
                EditorGUILayout.PropertyField(m_DecalTextureSlots, new GUIContent("Map Slots", "Slices of each texture array: the distinct maps the clustered decals of one frame can use (up to 256)."));
                if (!m_DecalTextureResolution.hasMultipleDifferentValues && !m_DecalTextureSlots.hasMultipleDifferentValues)
                {
                    double decalRes = Mathf.Max(0, m_DecalTextureResolution.intValue);
                    int decalSlots = Mathf.Max(0, m_DecalTextureSlots.intValue);
                    // RGBA8 sRGB base color + RG8 normal + RGBA8 mask per slice.
                    double decalMiB = decalRes * decalRes * 10.0 * decalSlots * (4.0 / 3.0) / (1024.0 * 1024.0);
                    InfinityInspectorGUI.DrawMemoryReadout("Estimated Decal Map VRAM", decalMiB,
                        decalRes > 0 && decalSlots > 0 ? $"3 x {decalSlots} slices + Mips, each array once a decal uses its map" : "Disabled");
                }
            }
            InfinityInspectorGUI.EndFoldout();

            // 6. Analytic Shadow
            if (InfinityInspectorGUI.BeginFoldout(FoldoutPrefix + "AnalyticShadow", "Analytic Shadow"))
            {
                DrawResolvedField(m_EnableAnalyticShadow, new GUIContent("Analytic Shadow", "Enables InfinityAnalyticOccluder volumes for low-frequency indirect occlusion and direct soft shadows."), ConfigFieldState.Supported);
                ++EditorGUI.indentLevel;
                DrawResolvedField(m_EnableAnalyticIndirectOcclusion, new GUIContent("Indirect Occlusion", "Hemisphere visibility modulation on ambient indirect lighting."), resolvedConfig.analyticIndirectState);
                DrawResolvedField(m_EnableAnalyticDirectShadow, new GUIContent("Direct Soft Shadow", "Per-light analytical cone visibility attenuation on directional and local lights."), resolvedConfig.analyticDirectState);
                --EditorGUI.indentLevel;
            }
            InfinityInspectorGUI.EndFoldout();

            // 7. Temporal Reconstruction (TRC)
            if (InfinityInspectorGUI.BeginFoldout(FoldoutPrefix + "TemporalReconstruction", "Temporal Reconstruction"))
            {
                DrawResolvedField(m_TemporalBackend, new GUIContent("Temporal Backend", "Unified Temporal Reconstruction backend (Native, STP, FSR 3.1, SGSR v2, or platform-gated XeSS/DLSS)."), resolvedConfig.temporalBackendState, allowEditWhenUnsupported: true);
                DrawResolvedField(m_TemporalMode, new GUIContent("Reconstruction Mode", "NativeAA (1.0x) or Upscaling driven by the quality tier table."),
                    resolvedConfig.temporalModeState, lockedValue: resolvedConfig.effectiveTemporalMode);
                DrawResolvedField(m_TemporalQuality, new GUIContent("Upscale Quality", "Fixed quality preset scale factor active in Upscaling mode."), resolvedConfig.temporalQualityState);
                using (new EditorGUI.DisabledScope(true))
                {
                    EditorGUILayout.TextField(new GUIContent("Effective Scale", "Resolved internal resolution scale for the active backend, mode, and quality preset."),
                        $"{resolvedConfig.effectiveRenderScale * 100.0f:0.#}% ({resolvedConfig.effectiveRenderScale:0.00}x)");
                    EditorGUILayout.FloatField(new GUIContent("Texture Mip Bias", "O(1) per-camera surface mip bias applied in ViewUniform."), resolvedConfig.effectiveTemporalMipBias);
                }
                DrawResolvedField(m_TemporalSharpness, new GUIContent("Output Sharpness", "Display-only sharpening strength (never fed back into temporal history)."), resolvedConfig.temporalSharpnessState);
            }
            InfinityInspectorGUI.EndFoldout();

            // 8. Advanced
            if (InfinityInspectorGUI.BeginFoldout(FoldoutPrefix + "Advanced", "Advanced"))
            {
                EditorGUILayout.LabelField("Frame Settings · Cameras", EditorStyles.miniBoldLabel);
                InfinityTech.Rendering.Editor.InfinityFrameSettingsGUI.DrawSettings(serializedObject.FindProperty("defaultFrameSettings"));
                EditorGUILayout.Space();
                EditorGUILayout.LabelField("Frame Settings · Reflection Probe Captures", EditorStyles.miniBoldLabel);
                InfinityTech.Rendering.Editor.InfinityFrameSettingsGUI.DrawSettings(serializedObject.FindProperty("reflectionFrameSettings"));
                EditorGUILayout.Space();
                EditorGUILayout.LabelField("Default Materials", EditorStyles.miniBoldLabel);
                EditorGUILayout.PropertyField(m_DefaultShader, new GUIContent("Default Shader"));
                EditorGUILayout.PropertyField(m_DefaultMaterial, new GUIContent("Default Material"));
                EditorGUILayout.PropertyField(m_DefaultParticleMaterial, new GUIContent("Default Particle Material"));
                EditorGUILayout.PropertyField(m_DefaultLineMaterial, new GUIContent("Default Line Material"));
                EditorGUILayout.PropertyField(m_DefaultTerrainMaterial, new GUIContent("Default Terrain Material"));
                EditorGUILayout.PropertyField(m_Default2DMaterial, new GUIContent("Default 2D Material"));
            }
            InfinityInspectorGUI.EndFoldout();

            EditorGUILayout.Space();
            if (GraphicsSettings.TryGetRenderPipelineSettings(out InfinityRenderPipelineRuntimeShaders shaders) && shaders != null)
            {
                bool allTemporalPresent = shaders.taaShader != null
                    && shaders.temporalStpShader != null
                    && shaders.temporalFsrShader != null
                    && shaders.temporalSgsrShader != null;
                EditorGUILayout.HelpBox(allTemporalPresent
                    ? "Runtime shaders resolved from Global Settings."
                    : "Runtime shaders are registered, but one or more Temporal shaders (TAA, STP, FSR, SGSR) are missing. Open Project Settings > Graphics > Infinity RP.",
                    allTemporalPresent ? MessageType.Info : MessageType.Warning);
            }
            else
            {
                EditorGUILayout.HelpBox("Infinity Global Settings / RuntimeShaders are not registered. Open Project Settings > Graphics.", MessageType.Error);
            }

            serializedObject.ApplyModifiedProperties();
        }
    }
}
