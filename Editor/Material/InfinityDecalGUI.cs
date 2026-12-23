using UnityEditor;
using UnityEngine;
using InfinityTech.Rendering.Decal;
using InfinityTech.Rendering.MaterialPipeline;

namespace InfinityTech.Rendering.Editor
{
    /// <summary>
    /// The inspector of InfinityPipeline/Decal and of Infinity Decal Shader Graphs (named by string in the shader and in
    /// Editor/ShaderGraph/InfinityDecalSubTarget.cs): the drawn target (DBuffer before the GBuffer, or the GBuffer blend
    /// after it with Replace Normal), then the decal look of InfinityPipeline/Decal or the graph's own inputs. After an
    /// edit, every selected material gets its texture keywords and the pass enables of its target.
    /// </summary>
    public sealed class InfinityDecalGUI : ShaderGUI
    {
        private static readonly string[] s_Targets = { "DBuffer", "GBuffer" };
        private static readonly GUIContent s_TargetLabel = new GUIContent("Target", "DBuffer draws before the GBuffer, so baked and indirect lighting see the decal. GBuffer blends into the stored surface after it.");
        private static readonly GUIContent s_ReplaceNormalLabel = new GUIContent("Replace Normal", "Clip-replaces the GBuffer channels the decal affects, the normal with Affect Normal, where it covers at least half. The mask's material opacity does not weight it.");
        private static readonly GUIContent s_BaseMapLabel = new GUIContent("Base Map", "RGB color and A opacity, times Base Color.");
        private static readonly GUIContent s_NormalMapLabel = new GUIContent("Normal Map", "Tangent normal in the projector frame: x along the box's right axis, y along its forward axis.");
        private static readonly GUIContent s_MaskMapLabel = new GUIContent("Mask Map", "R metallic scale, G occlusion, B material opacity, A roughness scale.");
        private static readonly GUIContent s_AffectNormalLabel = new GUIContent("Normal", "On the GBuffer target only Replace Normal writes the normal.");
        private static readonly GUIContent s_AffectMaterialLabel = new GUIContent("Material", "Roughness, metallic and specular level, weighted by the mask's B.");

        public override void OnGUI(MaterialEditor materialEditor, MaterialProperty[] properties)
        {
            EditorGUI.BeginChangeCheck();
            EditorGUILayout.LabelField("Decal Options", EditorStyles.boldLabel);
            MaterialProperty target = FindProperty("_DecalTarget", properties);
            DrawTarget(target);
            if (target.hasMixedValue || target.floatValue == (float)EDecalTarget.GBuffer)
            {
                materialEditor.ShaderProperty(FindProperty("_DecalReplaceNormal", properties), s_ReplaceNormalLabel);
            }

            if (FindProperty("_BaseMap", properties, false) != null)
            {
                DrawDecalLook(materialEditor, properties);
            }
            else
            {
                EditorGUILayout.Space();
                EditorGUILayout.LabelField("Graph Inputs", EditorStyles.boldLabel);
                materialEditor.PropertiesDefaultGUI(properties);
            }

            EditorGUILayout.Space();
            materialEditor.RenderQueueField();
            materialEditor.EnableInstancingField();
            if (EditorGUI.EndChangeCheck())
            {
                foreach (Object item in materialEditor.targets)
                {
                    if (item is Material material)
                    {
                        ApplyMaterialState(material);
                    }
                }
            }
        }

        public override void AssignNewShaderToMaterial(Material material, Shader oldShader, Shader newShader)
        {
            base.AssignNewShaderToMaterial(material, oldShader, newShader);
            ApplyMaterialState(material);
        }

        // Validation reads and never writes: an invalid target is raised where it is read.
        public override void ValidateMaterial(Material material)
        {
            DecalTargetUtility.Read(material);
        }

        private static void ApplyMaterialState(Material material)
        {
            MaterialKeywordUtility.ApplyTextureKeywords(material);
            DecalTargetUtility.ApplyPassState(material);
        }

        private static void DrawTarget(MaterialProperty target)
        {
            EditorGUI.showMixedValue = target.hasMixedValue;
            int value = EditorGUILayout.Popup(s_TargetLabel, Mathf.Clamp((int)target.floatValue, 0, s_Targets.Length - 1), s_Targets);
            EditorGUI.showMixedValue = false;
            if (value != (int)target.floatValue)
            {
                target.floatValue = value;
            }
        }

        private static void DrawDecalLook(MaterialEditor materialEditor, MaterialProperty[] properties)
        {
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Surface Inputs", EditorStyles.boldLabel);
            materialEditor.TexturePropertySingleLine(s_BaseMapLabel, FindProperty("_BaseMap", properties), FindProperty("_BaseColor", properties));
            materialEditor.TexturePropertySingleLine(s_NormalMapLabel, FindProperty("_NormalMap", properties), FindProperty("_NormalScale", properties));
            materialEditor.TexturePropertySingleLine(s_MaskMapLabel, FindProperty("_MaskMap", properties));
            materialEditor.ShaderProperty(FindProperty("_Roughness", properties), "Roughness");
            materialEditor.ShaderProperty(FindProperty("_Metallic", properties), "Metallic");
            materialEditor.ShaderProperty(FindProperty("_SpecularLevel", properties), "Specular Level");

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Affect", EditorStyles.boldLabel);
            materialEditor.ShaderProperty(FindProperty("_AffectBaseColor", properties), "Base Color");
            materialEditor.ShaderProperty(FindProperty("_AffectNormal", properties), s_AffectNormalLabel);
            materialEditor.ShaderProperty(FindProperty("_AffectMaterial", properties), s_AffectMaterialLabel);
        }
    }
}
