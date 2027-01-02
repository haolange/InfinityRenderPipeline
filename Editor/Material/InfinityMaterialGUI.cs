using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using InfinityTech.Rendering.MaterialPipeline;
using InfinityTech.Rendering.ShaderComposition.Editor;

namespace InfinityTech.Rendering.Editor
{
    /// <summary>
    /// The inspector of every composed shader (.infinityshader), drawn from its material schema: the preset the material's
    /// keywords match, the surface options, the surface parameters by group, the optical features and the parameters of
    /// the enabled ones. The material's local keywords are the only feature state; a preset is applied, never stored.
    /// After an edit the texture keywords and, for a routed shader, the route state are applied to every target.
    /// </summary>
    public sealed class InfinityMaterialGUI : ShaderGUI
    {
        private const string FoldoutPrefix = "InfinityRP.MaterialGUI.Foldout.";
        private const string SurfaceOptionsGroup = "Surface Options";

        public override void OnGUI(MaterialEditor materialEditor, MaterialProperty[] properties)
        {
            var material = (Material)materialEditor.target;
            InfinityMaterialSchemaAsset schema = InfinityShaderImporter.LoadSchema(material.shader);
            if (schema == null)
            {
                EditorGUILayout.HelpBox("This shader has no Infinity material schema; its composition did not import. See the Console.", MessageType.Error);
                return;
            }

            EditorGUI.BeginChangeCheck();
            DrawPresets(materialEditor, schema, material);
            DrawGroup(materialEditor, properties, schema, SurfaceOptionsGroup, material, true);
            DrawRouteNotice(schema, material);
            foreach (string group in Groups(schema))
            {
                if (group != SurfaceOptionsGroup && !FeatureOnlyGroup(schema, group))
                {
                    DrawGroup(materialEditor, properties, schema, group, material, false);
                }
            }
            DrawFeatures(materialEditor, properties, schema, material);
            if (HasProperty(schema, "_EmissionColor"))
            {
                EditorGUILayout.Space();
                materialEditor.LightmapEmissionFlagsProperty(0, true, true);
            }
            EditorGUILayout.Space();
            if (!DrawTranslucentResolution(materialEditor))
                materialEditor.RenderQueueField();
            materialEditor.EnableInstancingField();
            materialEditor.DoubleSidedGIField();
            if (EditorGUI.EndChangeCheck())
            {
                ApplyMaterialState(materialEditor, schema.routesDeferred || schema.routesForward);
            }
        }

        internal static bool DrawTranslucentResolution(MaterialEditor editor)
        {
            var material = (Material)editor.target;
            foreach (Material selected in editor.targets)
            {
                if (selected.HasProperty("_TranslucentStage"))
                {
                    float stage = selected.GetFloat("_TranslucentStage");
                    if (stage != 1 && stage != 3)
                        return false;
                }
                else if (selected.FindPass("RasterTranslucentT2Pass") < 0)
                    return false;
            }
            bool half = material.renderQueue == MaterialRouteUtility.HalfResolutionQueue;
            bool mixed = EditorGUI.showMixedValue;
            foreach (Material selected in editor.targets)
                EditorGUI.showMixedValue |= (selected.renderQueue == MaterialRouteUtility.HalfResolutionQueue) != half;
            EditorGUI.BeginChangeCheck();
            half = EditorGUILayout.Toggle(new GUIContent("Half Resolution", "Render after full-resolution surfaces in the same stage. Use Full for intersecting layers."), half);
            EditorGUI.showMixedValue = mixed;
            if (EditorGUI.EndChangeCheck())
            {
                editor.RegisterPropertyChangeUndo("Translucent Resolution");
                foreach (Material target in editor.targets)
                    target.renderQueue = half ? MaterialRouteUtility.HalfResolutionQueue : (int)UnityEngine.Rendering.RenderQueue.Transparent;
            }
            return true;
        }

        public override void AssignNewShaderToMaterial(Material material, Shader oldShader, Shader newShader)
        {
            base.AssignNewShaderToMaterial(material, oldShader, newShader);
            InfinityMaterialSchemaAsset schema = InfinityShaderImporter.LoadSchema(newShader);
            MaterialKeywordUtility.ApplyTextureKeywords(material);
            if (schema != null && (schema.routesDeferred || schema.routesForward))
            {
                MaterialRouteUtility.ApplyPassState(material);
            }
        }

        // Validation reads; it never writes keywords or routes.
        public override void ValidateMaterial(Material material)
        {
            InfinityMaterialSchemaAsset schema = InfinityShaderImporter.LoadSchema(material.shader);
            if (schema != null && (schema.routesDeferred || schema.routesForward))
            {
                MaterialRouteUtility.Read(material, out _, out _);
            }
        }

        // The texture keywords and, for a routed shader, the route state of every edited material; ApplyPassState notifies
        // the mesh components that draw it.
        internal static void ApplyMaterialState(MaterialEditor materialEditor, bool routed)
        {
            foreach (Object target in materialEditor.targets)
            {
                if (target is Material material)
                {
                    MaterialKeywordUtility.ApplyTextureKeywords(material);
                    if (routed)
                    {
                        MaterialRouteUtility.ApplyPassState(material);
                    }
                }
            }
        }

        #region Presets

        private static void DrawPresets(MaterialEditor materialEditor, InfinityMaterialSchemaAsset schema, Material material)
        {
            if (schema.presets.Length == 0)
            {
                return;
            }
            var names = new string[schema.presets.Length + 1];
            names[0] = "Custom";
            int current = 0;
            for (int index = 0; index < schema.presets.Length; ++index)
            {
                names[index + 1] = schema.presets[index].name;
                if (current == 0 && PresetMatches(schema, schema.presets[index], material))
                {
                    current = index + 1;
                }
            }
            int chosen = EditorGUILayout.Popup(new GUIContent("Preset", "The preset whose features the material's keywords match. Choosing one applies its features and values."), current, names);
            if (chosen != current && chosen > 0)
            {
                ApplyPreset(materialEditor, schema, schema.presets[chosen - 1]);
            }
            EditorGUILayout.Space();
        }

        // A preset matches when exactly its feature keywords are on among the selectable features.
        private static bool PresetMatches(InfinityMaterialSchemaAsset schema, InfinityMaterialSchemaAsset.Preset preset, Material material)
        {
            foreach (InfinityMaterialSchemaAsset.Feature feature in schema.features)
            {
                if (!Selectable(feature))
                {
                    continue;
                }
                foreach (string keyword in feature.keywords)
                {
                    bool wanted = System.Array.IndexOf(preset.keywords, keyword) >= 0;
                    if (material.IsKeywordEnabled(new LocalKeyword(material.shader, keyword)) != wanted)
                    {
                        return false;
                    }
                }
            }
            return true;
        }

        private static void ApplyPreset(MaterialEditor materialEditor, InfinityMaterialSchemaAsset schema, InfinityMaterialSchemaAsset.Preset preset)
        {
            Undo.RecordObjects(materialEditor.targets, "Apply Preset " + preset.name);
            foreach (Object target in materialEditor.targets)
            {
                if (!(target is Material material))
                {
                    continue;
                }
                foreach (InfinityMaterialSchemaAsset.Feature feature in schema.features)
                {
                    if (!Selectable(feature))
                    {
                        continue;
                    }
                    foreach (string keyword in feature.keywords)
                    {
                        material.SetKeyword(new LocalKeyword(material.shader, keyword), System.Array.IndexOf(preset.keywords, keyword) >= 0);
                    }
                }
                foreach (InfinityMaterialSchemaAsset.PresetValue value in preset.values)
                {
                    int id = Shader.PropertyToID(value.property);
                    switch (material.shader.GetPropertyType(material.shader.FindPropertyIndex(value.property)))
                    {
                        case ShaderPropertyType.Color:
                            material.SetColor(id, new Color(value.numbers[0], value.numbers[1], value.numbers[2], value.numbers[3]));
                            break;
                        case ShaderPropertyType.Vector:
                            material.SetVector(id, new Vector4(value.numbers[0], value.numbers[1], value.numbers[2], value.numbers[3]));
                            break;
                        default:
                            material.SetFloat(id, value.numbers[0]);
                            break;
                    }
                }
            }
        }

        #endregion Presets

        #region Groups

        private static List<string> Groups(InfinityMaterialSchemaAsset schema)
        {
            var groups = new List<string>();
            foreach (InfinityMaterialSchemaAsset.Parameter parameter in schema.parameters)
            {
                if (!groups.Contains(parameter.group))
                {
                    groups.Add(parameter.group);
                }
            }
            return groups;
        }

        // A group whose every parameter belongs to an optical feature is drawn with that feature.
        private static bool FeatureOnlyGroup(InfinityMaterialSchemaAsset schema, string group)
        {
            foreach (InfinityMaterialSchemaAsset.Parameter parameter in schema.parameters)
            {
                if (parameter.group == group && (string.IsNullOrEmpty(parameter.feature) || IsOption(schema, parameter.feature)))
                {
                    return false;
                }
            }
            return true;
        }

        private static void DrawGroup(MaterialEditor materialEditor, MaterialProperty[] properties, InfinityMaterialSchemaAsset schema, string group, Material material, bool defaultOpen)
        {
            if (!Foldout(group, defaultOpen))
            {
                return;
            }
            EditorGUI.indentLevel++;
            if (group == SurfaceOptionsGroup)
            {
                foreach (InfinityMaterialSchemaAsset.Feature feature in schema.features)
                {
                    if (feature.option && !feature.engine && string.IsNullOrEmpty(feature.autoTexture))
                    {
                        DrawFeatureToggle(materialEditor, feature, material);
                    }
                }
            }
            foreach (InfinityMaterialSchemaAsset.Parameter parameter in schema.parameters)
            {
                if (parameter.group != group || parameter.hidden)
                {
                    continue;
                }
                if (!string.IsNullOrEmpty(parameter.feature) && (!IsOption(schema, parameter.feature) || !FeatureEnabled(schema, parameter.feature, material)))
                {
                    continue;
                }
                DrawParameter(materialEditor, properties, parameter);
            }
            EditorGUI.indentLevel--;
            EditorGUILayout.Space();
        }

        private static void DrawParameter(MaterialEditor materialEditor, MaterialProperty[] properties, InfinityMaterialSchemaAsset.Parameter parameter)
        {
            MaterialProperty property = FindProperty(parameter.name, properties, false);
            if (property == null)
            {
                return;
            }
            var label = new GUIContent(parameter.display, parameter.tooltip);
            if (parameter.texture)
            {
                materialEditor.TexturePropertySingleLine(label, property);
                if (property.propertyFlags.HasFlag(UnityEngine.Rendering.ShaderPropertyFlags.NoScaleOffset) == false)
                {
                    EditorGUI.indentLevel++;
                    materialEditor.TextureScaleOffsetProperty(property);
                    EditorGUI.indentLevel--;
                }
                return;
            }
            materialEditor.ShaderProperty(property, label);
        }

        private static void DrawRouteNotice(InfinityMaterialSchemaAsset schema, Material material)
        {
            foreach (InfinityMaterialSchemaAsset.Feature feature in schema.features)
            {
                if (feature.forward && FeatureEnabled(schema, feature.name, material))
                {
                    EditorGUILayout.HelpBox(feature.display + " requires the Forward route.", MessageType.Info);
                    return;
                }
            }
        }

        #endregion Groups

        #region Features

        private static void DrawFeatures(MaterialEditor materialEditor, MaterialProperty[] properties, InfinityMaterialSchemaAsset schema, Material material)
        {
            bool any = false;
            foreach (InfinityMaterialSchemaAsset.Feature feature in schema.features)
            {
                any |= Selectable(feature) && !feature.option;
            }
            if (!any || !Foldout("Features", true))
            {
                return;
            }
            EditorGUI.indentLevel++;
            foreach (InfinityMaterialSchemaAsset.Feature feature in schema.features)
            {
                if (!Selectable(feature) || feature.option)
                {
                    continue;
                }
                DrawFeatureToggle(materialEditor, feature, material);
                if (!FeatureEnabled(schema, feature.name, material))
                {
                    continue;
                }
                EditorGUI.indentLevel++;
                bool profile = false;
                foreach (InfinityMaterialSchemaAsset.Parameter parameter in schema.parameters)
                {
                    if (parameter.feature == feature.name && !parameter.hidden)
                    {
                        DrawParameter(materialEditor, properties, parameter);
                        profile |= parameter.name == DiffusionProfileProperty;
                    }
                }
                if (profile)
                {
                    DrawProfileWarning(material);
                }
                EditorGUI.indentLevel--;
            }
            EditorGUI.indentLevel--;
        }

        private const string DiffusionProfileProperty = "_DiffusionProfileIndex";

        // The profile index selects a slot of the active pipeline asset's Diffusion Profile list; outside the list or on
        // an empty slot the surface scatters nothing.
        private static void DrawProfileWarning(Material material)
        {
            var asset = GraphicsSettings.currentRenderPipeline as InfinityTech.Rendering.Pipeline.InfinityRenderPipelineAsset;
            DiffusionProfile[] profiles = asset != null ? asset.ReadDiffusionProfiles() : null;
            int index = (int)material.GetFloat(DiffusionProfileProperty);
            if (profiles == null || index >= profiles.Length)
            {
                EditorGUILayout.HelpBox("Diffusion profile " + index + " is outside the pipeline asset's Diffusion Profile list; this surface does not scatter.", MessageType.Warning);
            }
            else if (profiles[index] == null)
            {
                EditorGUILayout.HelpBox("Diffusion profile slot " + index + " is empty; this surface does not scatter.", MessageType.Warning);
            }
        }

        // One keyword: a toggle. Several: a popup with Off and the options.
        private static void DrawFeatureToggle(MaterialEditor materialEditor, InfinityMaterialSchemaAsset.Feature feature, Material material)
        {
            Shader shader = material.shader;
            int current = 0;
            for (int index = 0; index < feature.keywords.Length; ++index)
            {
                if (material.IsKeywordEnabled(new LocalKeyword(shader, feature.keywords[index])))
                {
                    current = index + 1;
                    break;
                }
            }
            int chosen;
            if (feature.keywords.Length == 1)
            {
                chosen = EditorGUILayout.Toggle(feature.display, current == 1) ? 1 : 0;
            }
            else
            {
                var options = new string[feature.keywords.Length + 1];
                options[0] = "Off";
                for (int index = 0; index < feature.keywords.Length; ++index)
                {
                    options[index + 1] = index < feature.options.Length ? feature.options[index] : feature.keywords[index];
                }
                chosen = EditorGUILayout.Popup(feature.display, current, options);
            }
            if (chosen == current)
            {
                return;
            }
            Undo.RecordObjects(materialEditor.targets, "Set " + feature.display);
            foreach (Object target in materialEditor.targets)
            {
                if (target is Material edited)
                {
                    for (int index = 0; index < feature.keywords.Length; ++index)
                    {
                        edited.SetKeyword(new LocalKeyword(edited.shader, feature.keywords[index]), index + 1 == chosen);
                    }
                }
            }
        }

        // A feature the user selects: not engine-owned and not following a texture.
        private static bool Selectable(InfinityMaterialSchemaAsset.Feature feature)
        {
            return !feature.engine && string.IsNullOrEmpty(feature.autoTexture);
        }

        private static bool IsOption(InfinityMaterialSchemaAsset schema, string featureName)
        {
            foreach (InfinityMaterialSchemaAsset.Feature feature in schema.features)
            {
                if (feature.name == featureName)
                {
                    return feature.option || !Selectable(feature);
                }
            }
            return false;
        }

        private static bool FeatureEnabled(InfinityMaterialSchemaAsset schema, string featureName, Material material)
        {
            foreach (InfinityMaterialSchemaAsset.Feature feature in schema.features)
            {
                if (feature.name != featureName)
                {
                    continue;
                }
                // A texture feature's parameters (its texture) are always drawn; the keyword follows the texture.
                if (!string.IsNullOrEmpty(feature.autoTexture))
                {
                    return true;
                }
                foreach (string keyword in feature.keywords)
                {
                    if (material.IsKeywordEnabled(new LocalKeyword(material.shader, keyword)))
                    {
                        return true;
                    }
                }
                return false;
            }
            return false;
        }

        #endregion Features

        private static bool HasProperty(InfinityMaterialSchemaAsset schema, string name)
        {
            foreach (InfinityMaterialSchemaAsset.Parameter parameter in schema.parameters)
            {
                if (parameter.name == name)
                {
                    return true;
                }
            }
            return false;
        }

        private static bool Foldout(string title, bool defaultOpen)
        {
            string key = FoldoutPrefix + title;
            bool open = SessionState.GetBool(key, defaultOpen);
            bool next = EditorGUILayout.Foldout(open, title, true, EditorStyles.foldoutHeader);
            if (next != open)
            {
                SessionState.SetBool(key, next);
            }
            return next;
        }
    }
}
