using UnityEditor;
using UnityEngine;
using InfinityTech.Rendering.Pipeline;
using InfinityTech.Rendering.MaterialPipeline;

namespace InfinityTech.Rendering.Editor
{
    // Material GUI of Infinity Lit Shader Graphs (named by string in Editor/ShaderGraph/InfinityLitSubTarget.cs). The
    // graph's own properties draw as usual; the routing properties the target adds are hidden floats, drawn here with
    // the same choices as InfinityPipeline/Surface, and a route change applies the pass enables through MaterialRouteUtility.
    public class InfinityShaderGraphLitGUI : ShaderGUI
    {
        private static readonly string[] s_Routes = { "Deferred", "Forward" };
        private static readonly string[] s_Stages = { "None", "T0", "T1", "T2" };

        public override void OnGUI(MaterialEditor materialEditor, MaterialProperty[] properties)
        {
            EditorGUILayout.LabelField("Surface Options", EditorStyles.boldLabel);
            EditorGUI.BeginChangeCheck();
            Popup(FindProperty("_SurfaceRoute", properties, false), "Surface Route", s_Routes);
            MaterialProperty stage = FindProperty("_TranslucentStage", properties, false);
            Popup(stage, "Translucent Stage", s_Stages);
            if (stage != null && !stage.hasMixedValue && stage.floatValue == 2)
                Float(materialEditor, FindProperty("_RefractionStrength", properties, false), "Refraction Strength");
            InfinityMaterialGUI.DrawTranslucentResolution(materialEditor);
            bool routeChanged = EditorGUI.EndChangeCheck();

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Graph Inputs", EditorStyles.boldLabel);
            materialEditor.PropertiesDefaultGUI(properties);

            // Keep GI explicit: graph emission cannot be inferred from a fixed _EmissionColor property.
            EditorGUILayout.LabelField("Baked Emission", EditorStyles.boldLabel);
            materialEditor.LightmapEmissionFlagsProperty(0, true, true);

            if (routeChanged)
                InfinityMaterialGUI.ApplyMaterialState(materialEditor, true);
        }

        public override void AssignNewShaderToMaterial(Material material, Shader oldShader, Shader newShader)
        {
            base.AssignNewShaderToMaterial(material, oldShader, newShader);
            MaterialRouteUtility.ApplyPassState(material);
        }

        public override void ValidateMaterial(Material material)
        {
            MaterialRouteUtility.Read(material, out _, out _);
        }

        private static void Popup(MaterialProperty property, string label, string[] options)
        {
            if (property == null)
            {
                return;
            }
            EditorGUI.showMixedValue = property.hasMixedValue;
            int value = EditorGUILayout.Popup(label, Mathf.Clamp((int)property.floatValue, 0, options.Length - 1), options);
            EditorGUI.showMixedValue = false;
            if (value != (int)property.floatValue)
            {
                property.floatValue = value;
            }
        }

        private static void Float(MaterialEditor materialEditor, MaterialProperty property, string label)
        {
            if (property != null)
            {
                materialEditor.FloatProperty(property, label);
            }
        }
    }
}
