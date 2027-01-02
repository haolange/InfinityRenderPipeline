using System;
using System.Collections.Generic;
using InfinityTech.Rendering.Editor;
using InfinityTech.Rendering.LightPipeline;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UIElements;

namespace InfinityTech.Rendering.Pipeline.Editor
{
    [CanEditMultipleObjects]
    [CustomEditor(typeof(InfinityRenderPipelineAsset))]
    public class InfinityRenderPipelineAssetEditor : UnityEditor.Editor
    {
        internal const string GraphicsPage = "Project/Graphics/InfinityRP";
        internal const string QualityPage = "Project/Quality/InfinityRP";

        internal static double EstimateShadowAtlasMiB(int cascadeTileResolution, int localWidth, int localHeight, int cachedWidth)
        {
            double cascadeAtlas = 2.0 * Mathf.Max(0, cascadeTileResolution);
            ShadowAllocator.ResolveLocalAtlasSize(localWidth, localHeight, out int width, out int height);
            return (cascadeAtlas * cascadeAtlas + (double)width * height + (double)Mathf.Max(0, cachedWidth) * height)
                * 4.0 / (1024.0 * 1024.0);
        }

        public override VisualElement CreateInspectorGUI() => CreateSettings(serializedObject, false);

        internal static void ApplyStyle(VisualElement root)
        {
            root.AddToClassList("irp-asset");
            root.styleSheets.Add(AssetDatabase.LoadAssetAtPath<StyleSheet>(
                InfinityRenderPipelineGlobalSettings.PackagePath + "/Editor/Pipeline/InfinityPipelineSettings.uss"));
        }

        internal static VisualElement CreateSettings(SerializedObject owner, bool project)
        {
            var root = new VisualElement { name = "infinity-pipeline-settings" };
            ApplyStyle(root);
            var toolbar = new Toolbar();
            var search = new ToolbarSearchField { style = { flexGrow = 1, minWidth = 45, flexShrink = 1 }, tooltip = "Find a setting or group" };
            toolbar.Add(search);
            root.Add(toolbar);

            var groups = new List<Foldout>();
            var summaries = new Dictionary<Foldout, Label>();
            var expanded = new Dictionary<Foldout, bool>();
            var statuses = new List<(VisualElement field, HelpBox hint, Func<EffectivePipelineConfiguration, ConfigFieldState> resolve)>();
            var empty = new Label("No matching settings.");
            var effective = new HelpBox("", HelpBoxMessageType.Info);
            root.Add(effective);
            root.Add(empty);

            Foldout Section(string title, bool open = false, Foldout parent = null)
            {
                string key = "InfinityRP.Asset.Foldout." + title;
                var group = new Foldout { text = title, name = title };
                group.AddToClassList(parent == null ? "irp-section" : "irp-subsection");
                var summary = new Label { pickingMode = PickingMode.Ignore };
                summary.AddToClassList("irp-summary");
                group.Q<Toggle>().Add(summary);
                summaries.Add(group, summary);
                groups.Add(group);
                expanded[group] = SessionState.GetBool(key, open);
                group.SetValueWithoutNotify(expanded[group]);
                group.RegisterValueChangedCallback(change =>
                {
                    if (change.target != group || !string.IsNullOrEmpty(search.value)) return;
                    expanded[group] = change.newValue;
                    SessionState.SetBool(key, change.newValue);
                });
                (parent as VisualElement ?? root).Add(group);
                return group;
            }

            SerializedProperty Value(string path) => owner.FindProperty(path);
            PropertyField Field(VisualElement parent, string path, string label, string hint = "")
            {
                var field = new PropertyField(Value(path), label) { tooltip = hint, name = path };
                parent.Add(field);
                return field;
            }

            void Explain(VisualElement parent, VisualElement field, Func<EffectivePipelineConfiguration, ConfigFieldState> resolve)
            {
                var hint = new HelpBox("", HelpBoxMessageType.Info);
                parent.Add(hint);
                statuses.Add((field, hint, resolve));
            }

            void Resolution(VisualElement parent, string path, string label, int min, int max, string zero = null, string hint = "")
            {
                SerializedProperty property = Value(path);
                string Format(int pixels) => pixels == 0 && zero != null ? zero : pixels + " px";
                var sizes = new List<int>();
                if (zero != null) sizes.Add(0);
                for (int size = min; size <= max; size *= 2) sizes.Add(size);
                var popup = new PopupField<int>(label, sizes, 0, Format, Format) { name = path, tooltip = hint };
                popup.AddToClassList(BaseField<int>.alignedFieldUssClassName);
                void UpdateResolution(SerializedProperty current)
                {
                    popup.SetValueWithoutNotify(current.intValue);
                    popup.showMixedValue = current.hasMultipleDifferentValues;
                }
                popup.RegisterValueChangedCallback(change =>
                {
                    property.intValue = change.newValue;
                    owner.ApplyModifiedProperties();
                });
                popup.TrackPropertyValue(property, UpdateResolution);
                UpdateResolution(property);
                parent.Add(popup);
            }

            var rendering = Section("Rendering", true);
            Field(rendering, "enableSRPBatch", "SRP Batcher");
            Field(rendering, "enableInstanceBatch", "GPU Instancing");
            Field(rendering, "meshBackendPolicy", "Mesh Backend");
            Field(rendering, "enableRayTrace", "Unified Ray Tracing");
            Field(rendering, "m_QualityVolumeProfile", "Quality Volume Profile");
            Field(rendering, "outputMode", "Output Mode");
            var hdr = Field(rendering, "hdrEncoding", "HDR Encoding");

            var lighting = Section("Lighting", true);
            var direction = Section("Directional Shadows", true, lighting);
            Resolution(direction, "cascadeShadowMapResolution", "Cascade Tile Resolution", 512, 4096,
                hint: "The directional shadow atlas always uses a 2 × 2 tile layout.");
            var atlas = Readout(direction);
            direction.Add(new InfinityCascadeSplits(owner));

            var local = Section("Local Shadows", false, lighting);
            Resolution(local, "localShadowMapResolution", "Atlas Width", 512, 8192);
            Resolution(local, "localShadowMapHeight", "Atlas Height", 512, 8192, "Same as Width");
            Field(local, "maxShadowedLocalLights", "Max Shadowed Lights");
            Resolution(local, "cachedShadowAtlasWidth", "Cache Width", 1024, 8192, "Disabled", "Uses the local atlas height.");
            var shadowMemory = Readout(local);

            var filtering = Section("Shadow Filtering", false, lighting);
            Field(filtering, "shadowFilterQuality", "Quality");
            CreateShadowFilter(filtering, Value("shadowFilterQuality"), Value("customShadowFilter"));

            var cookies = Section("Cookies & IES", false, lighting);
            Resolution(cookies, "cookieAtlasResolution", "Atlas Resolution", 256, 4096, "Disabled");
            Resolution(cookies, "cookieMaxSize", "Max Cookie Size", 64, 1024);
            var cookieMemory = Readout(cookies);

            var probes = Section("Light Probes", false, lighting);
            Field(probes, "lightProbeSystem", "Light Probe System");
            var illumination = Field(probes, "m_GlobalIllumination", "Global Illumination");
            var adaptive = new VisualElement();
            probes.Add(adaptive);
            Field(adaptive, "probeVolumeSHBands", "SH Bands");
            Field(adaptive, "probeVolumeMemoryBudget", "Memory Budget");
            Field(adaptive, "supportProbeVolumeGPUStreaming", "GPU Streaming");
            Field(adaptive, "supportProbeVolumeDiskStreaming", "Disk Streaming");
            Field(adaptive, "supportProbeVolumeScenarios", "Lighting Scenarios");
            var blending = Field(adaptive, "supportProbeVolumeScenarioBlending", "Scenario Blending");
            var blendBudget = Field(adaptive, "probeVolumeBlendingMemoryBudget", "Blending Memory Budget");

            var reflection = Section("Reflection Probes", false, lighting);
            Resolution(reflection, "reflectionProbeResolution", "Face Resolution", 32, 1024, "Disabled");
            var slots = Field(reflection, "maxReflectionProbes", "Max Reflection Probes", "Each probe occupies six atlas slices.");
            var reflectionMemory = Readout(reflection);
            Explain(reflection, null, config => config.reflectionState);

            var analytic = Section("Analytic Shadows", false, lighting);
            Field(analytic, "m_EnableAnalyticShadow", "Analytic Shadows");
            Explain(analytic, Field(analytic, "m_EnableAnalyticIndirectOcclusion", "Indirect Occlusion"), config => config.analyticIndirectState);
            Explain(analytic, Field(analytic, "m_EnableAnalyticDirectShadow", "Direct Soft Shadow"), config => config.analyticDirectState);

            var surface = Section("Surface & Attachments");
            Explain(surface, null, config => config.colorPathState);
            Explain(surface, Field(surface, "m_DepthStencilFormat", "Depth Stencil Format"), config => config.depthStencilState);
            Field(surface, "m_EnableRenderingLayers", "Rendering Layers", "Four light channels per object in the sideband.");
            var formats = Readout(surface);
            var material = Section("Materials & Atmosphere");
            Field(material, "atmosphericalProfile", "Atmospherical Profile");
            Field(material, "diffusionProfiles", "Diffusion Profiles", "Skin materials address profiles by index from 0 to 14.");
            Explain(material, null, config => config.subsurfaceState);
            var profileWarning = new HelpBox("", HelpBoxMessageType.Warning);
            material.Add(profileWarning);

            var decals = Section("Clustered Decals", false, material);
            Resolution(decals, "decalTextureResolution", "Map Resolution", 128, 2048, "Disabled");
            var decalSlots = Field(decals, "decalTextureSlots", "Map Slots");
            var decalMemory = Readout(decals);
            var defaults = Section("Default Materials", false, material);
            Field(defaults, "m_DefaultShader", "Shader");
            Field(defaults, "m_DefaultMaterial", "Material");
            Field(defaults, "m_DefaultParticleMaterial", "Particles");
            Field(defaults, "m_DefaultLineMaterial", "Lines");
            Field(defaults, "m_DefaultTerrainMaterial", "Terrain");
            Field(defaults, "m_Default2DMaterial", "2D");

            var temporal = Section("Temporal Reconstruction");
            Explain(temporal, Field(temporal, "m_TemporalBackend", "Backend"), config => config.temporalBackendState);
            Explain(temporal, Field(temporal, "m_TemporalMode", "Mode"), config => config.temporalModeState);
            Explain(temporal, Field(temporal, "m_TemporalQuality", "Upscale Quality"), config => config.temporalQualityState);
            Explain(temporal, Field(temporal, "m_TemporalSharpness", "Output Sharpness"), config => config.temporalSharpnessState);
            var temporalSummary = Readout(temporal);
            var frames = Section("Default Frame Settings");
            var cameras = Section("Cameras", true, frames);
            cameras.Add(InfinityFrameSettingsGUI.CreateSettings(Value("defaultFrameSettings")));
            var reflections = Section("Reflection Captures", false, frames);
            reflections.Add(InfinityFrameSettingsGUI.CreateSettings(Value("reflectionFrameSettings")));
            var shaderInfo = new HelpBox("", HelpBoxMessageType.Warning);
            root.Add(shaderInfo);

            void Filter(string text)
            {
                string query = text.Trim();
                bool all = query.Length == 0;
                bool any = false;
                foreach (Foldout group in groups)
                {
                    bool match = all || group.text.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;
                    if (!match)
                    {
                        string keywords = group == direction ? "cascade splits count distance meters blend width" : "";
                        match = keywords.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;
                        if (!match)
                        {
                            group.Query<PropertyField>().ForEach(field =>
                                match |= field.label?.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0);
                            group.Query<TextElement>().ForEach(label =>
                                match |= label.text?.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0);
                        }
                    }
                    group.style.display = match ? DisplayStyle.Flex : DisplayStyle.None;
                    group.SetValueWithoutNotify(all ? expanded[group] : match);
                    if (match && !all)
                    {
                        for (var parent = group.GetFirstAncestorOfType<Foldout>(); parent != null; parent = parent.GetFirstAncestorOfType<Foldout>())
                        {
                            parent.style.display = DisplayStyle.Flex;
                            parent.SetValueWithoutNotify(true);
                        }
                    }
                    any |= match;
                }
                empty.style.display = any ? DisplayStyle.None : DisplayStyle.Flex;
            }
            Filter("");
            search.RegisterValueChangedCallback(change => Filter(change.newValue));
            void Collapse(bool shadows)
            {
                search.value = "";
                foreach (Foldout group in groups)
                    group.value = shadows && (group == lighting || group == direction);
            }
            toolbar.Add(new ToolbarButton(() => Collapse(true)) { text = "Shadows" });
            toolbar.Add(new ToolbarButton(() => Collapse(false)) { text = "Collapse all" });
            toolbar.Add(new ToolbarButton(() =>
            {
                if (project) EditorUtility.OpenPropertyEditor(owner.targetObject);
                else SettingsService.OpenProjectSettings(QualityPage);
            }) { text = project ? "Inspector ↗" : "Quality ↗" });

            bool Is(string property, int expected)
            {
                var field = Value(property);
                return field.hasMultipleDifferentValues || field.intValue == expected;
            }
            bool Enabled(string property)
            {
                var field = Value(property);
                return field.hasMultipleDifferentValues || field.boolValue;
            }
            bool Allocated(string property)
            {
                var field = Value(property);
                return field.hasMultipleDifferentValues || field.intValue > 0;
            }
            void Refresh(SerializedObject source)
            {
                hdr.SetEnabled(Is("outputMode", (int)EOutputMode.HDR));
                illumination.style.display = Is("lightProbeSystem", (int)ELightProbeSystem.GlobalIllumination) ? DisplayStyle.Flex : DisplayStyle.None;
                adaptive.style.display = Is("lightProbeSystem", (int)ELightProbeSystem.ProbeVolumes) ? DisplayStyle.Flex : DisplayStyle.None;
                blending.SetEnabled(Enabled("supportProbeVolumeScenarios"));
                blendBudget.SetEnabled(blending.enabledSelf && Enabled("supportProbeVolumeScenarioBlending"));
                slots.SetEnabled(Allocated("reflectionProbeResolution"));
                decalSlots.SetEnabled(Allocated("decalTextureResolution"));
                cookies.Q("cookieMaxSize").SetEnabled(Allocated("cookieAtlasResolution"));
                bool mixed = source.isEditingMultipleObjects;
                bool valid = InfinityInspectorGUI.AreCascadeSplitsValid(Value("cascadeSplitRatios").vector3Value);
                bool resolved = !mixed && valid;
                effective.style.display = resolved ? DisplayStyle.None : DisplayStyle.Flex;
                effective.text = mixed ? "Editing multiple assets. Effective settings and memory estimates are per asset."
                    : "Invalid cascade boundaries. Open Directional Shadows to reset the splits.";
                effective.messageType = mixed ? HelpBoxMessageType.Info : HelpBoxMessageType.Error;
                foreach (var item in statuses)
                {
                    item.hint.style.display = DisplayStyle.None;
                    item.field?.SetEnabled(true);
                }
                if (!resolved)
                {
                    foreach (Label summary in summaries.Values) summary.text = "";
                    atlas.text = shadowMemory.text = cookieMemory.text = reflectionMemory.text = decalMemory.text = formats.text = temporalSummary.text = "";
                    profileWarning.style.display = shaderInfo.style.display = DisplayStyle.None;
                    return;
                }
                var asset = (InfinityRenderPipelineAsset)source.targetObject;
                var config = asset.ResolveSettings(InfinityRenderPipelineResources.ResolveEditorTemporalPlanner()).config;
                foreach (var item in statuses)
                {
                    ConfigFieldState state = item.resolve(config);
                    if (state.status == EConfigStatus.Supported) continue;
                    item.field?.SetEnabled(state.status != EConfigStatus.Required && state.status != EConfigStatus.Inactive);
                    item.hint.text = state.reason;
                    item.hint.messageType = state.status == EConfigStatus.Conflict ? HelpBoxMessageType.Error :
                        state.status == EConfigStatus.Inactive ? HelpBoxMessageType.Info : HelpBoxMessageType.Warning;
                    item.hint.style.display = DisplayStyle.Flex;
                }
                int Number(string path) => Value(path).intValue;
                string Option(string path)
                {
                    SerializedProperty value = Value(path);
                    return value.enumDisplayNames[value.enumValueIndex];
                }
                summaries[rendering].text = Option("outputMode") + "  ·  " + Option("meshBackendPolicy");
                summaries[direction].text = $"{Number("cascadeCount")} cascades  ·  {Value("shadowDistance").floatValue:0.#} m";
                summaries[filtering].text = Option("shadowFilterQuality");
                summaries[probes].text = Option("lightProbeSystem");
                summaries[temporal].text = $"{config.effectiveTemporalBackend}  ·  {config.effectiveTemporalMode}";
                summaries[frames].text = "Camera & reflection";
                summaries[surface].text = $"{config.geometryColorBitsPerPixel} bit";
                int tile = Number("cascadeShadowMapResolution");
                atlas.text = $"Directional atlas    {tile * 2} × {tile * 2}   ·   2 × 2 tiles";
                int localWidth = Number("localShadowMapResolution");
                int localHeight = Number("localShadowMapHeight");
                int cache = Number("cachedShadowAtlasWidth");
                ShadowAllocator.ResolveLocalAtlasSize(localWidth, localHeight, out int width, out int height);
                summaries[local].text = $"{width} × {height}";
                shadowMemory.text = $"All shadow atlases    {EstimateShadowAtlasMiB(tile, localWidth, localHeight, cache):0.##} MiB   ·   D32F";
                cookieMemory.text = Estimate("Cookie atlas", Number("cookieAtlasResolution"), 4);
                reflectionMemory.text = Estimate("Reflection atlas", Number("reflectionProbeResolution"), 8 * 6 * Number("maxReflectionProbes"));
                decalMemory.text = Estimate("Decal maps", Number("decalTextureResolution"), 10 * Number("decalTextureSlots"));
                formats.text = $"GBuffer A / B    {EffectivePipelineConfiguration.GBufferAFormat} / {EffectivePipelineConfiguration.GBufferBFormat}\n" +
                    $"Scene color    {EffectivePipelineConfiguration.SceneColorFormat}\nSideband    {EffectivePipelineConfiguration.SidebandFormat} (on demand)\n" +
                    $"Motion    {EffectivePipelineConfiguration.MotionFormat}\nDepth stencil    {config.depthStencilFormat}";
                temporalSummary.text = $"Effective    {config.effectiveTemporalBackend}   ·   {config.effectiveTemporalMode}\n" +
                    $"Render scale    {config.effectiveRenderScale:0.#%}   ·   Texture mip bias    {config.effectiveTemporalMipBias:0.00}";
                SerializedProperty profiles = Value("diffusionProfiles");
                var missing = new List<int>();
                for (int index = 0; index < profiles.arraySize; ++index)
                    if (!profiles.GetArrayElementAtIndex(index).objectReferenceValue) missing.Add(index);
                profileWarning.style.display = missing.Count > 0 ? DisplayStyle.Flex : DisplayStyle.None;
                profileWarning.text = "Empty diffusion profile slots   " + string.Join(", ", missing);
                bool present = GraphicsSettings.TryGetRenderPipelineSettings(out InfinityRenderPipelineRuntimeShaders shaders)
                    && shaders != null && shaders.taaShader && shaders.temporalStpShader && shaders.temporalFsrShader && shaders.temporalSgsrShader;
                shaderInfo.text = "Runtime or temporal shaders are missing. Check Project Settings → Graphics → InfinityRP.";
                shaderInfo.style.display = present ? DisplayStyle.None : DisplayStyle.Flex;
            }
            root.TrackSerializedObjectValue(owner, Refresh);
            Refresh(owner);
            return root;
        }

        private static Label Readout(VisualElement group)
        {
            var label = new Label();
            label.AddToClassList("irp-readout");
            group.Add(label);
            return label;
        }

        private static string Estimate(string label, int size, int bytesPerPixel)
        {
            double total = (double)size * size * bytesPerPixel * (4.0 / 3.0) / (1024.0 * 1024.0);
            return total > 0 ? $"{label}    ≈ {total:0.##} MiB   ·   with mips" : label + "    Disabled";
        }

        private static void CreateShadowFilter(VisualElement group, SerializedProperty quality, SerializedProperty custom)
        {
            var preset = Readout(group);
            var customFields = new VisualElement();
            var copy = new Button(() =>
            {
                custom.boxedValue = QualityPresets.Select(QualityPresets.ShadowFilter, (EQualityLevel)quality.intValue);
                quality.intValue = (int)EQualityLevel.Custom;
                quality.serializedObject.ApplyModifiedProperties();
            }) { text = "Copy Preset to Custom" };
            group.Add(copy);
            group.Add(customFields);
            using var iterator = custom.Copy();
            using var end = custom.GetEndProperty();
            bool enterChildren = true;
            while (iterator.NextVisible(enterChildren) && !SerializedProperty.EqualContents(iterator, end))
            {
                enterChildren = false;
                customFields.Add(new PropertyField(iterator.Copy()));
            }
            void Refresh(SerializedProperty value)
            {
                var selected = (EQualityLevel)value.intValue;
                bool editable = selected == EQualityLevel.Custom || value.hasMultipleDifferentValues;
                customFields.style.display = editable ? DisplayStyle.Flex : DisplayStyle.None;
                copy.style.display = preset.style.display = editable ? DisplayStyle.None : DisplayStyle.Flex;
                if (editable) return;
                var filter = QualityPresets.Select(QualityPresets.ShadowFilter, selected);
                preset.text = $"PCF radius    {filter.pcfRadius}   ·   PCSS blocker / filter samples    {filter.pcssBlockerSamples} / {filter.pcssFilterSamples}\n" +
                    $"Max penumbra    {filter.pcssMaxPenumbra}   ·   EVSM exponent    {filter.evsmExponent}\n" +
                    $"Light bleeding reduction    {filter.lightBleedingReduction}   ·   Blur radius    {filter.momentBlurRadius}";
            }
            group.TrackPropertyValue(quality, Refresh);
            Refresh(quality);
        }
    }
}
