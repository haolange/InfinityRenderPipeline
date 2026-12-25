using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace InfinityTech.Rendering.Editor
{
    /// <summary>
    /// The inspector of InfinityPipeline/TerrainLit. The material owns height blending and the instanced per-pixel normal;
    /// the terrain's layers own _NORMALMAP and _MASKMAP, which follow whether any layer has a normal or a mask map
    /// whenever the terrain's layer UI is drawn (ITerrainLayerCustomUI). The engine owns the holes keyword and every
    /// layer texture and constant.
    /// </summary>
    public sealed class InfinityTerrainLitGUI : ShaderGUI, ITerrainLayerCustomUI
    {
        private const string HeightBlendKeyword = "_TERRAIN_BLEND_HEIGHT";
        private const string PerPixelNormalKeyword = "_TERRAIN_INSTANCED_PERPIXEL_NORMAL";
        private const string NormalMapKeyword = "_NORMALMAP";
        private const string MaskMapKeyword = "_MASKMAP";

        public override void OnGUI(MaterialEditor materialEditor, MaterialProperty[] properties)
        {
            var material = (Material)materialEditor.target;
            KeywordToggle(materialEditor, material, HeightBlendKeyword, new GUIContent("Height Blend", "Blend the layers by the height in their mask maps (four layers at most)."));
            if (material.IsKeywordEnabled(new LocalKeyword(material.shader, HeightBlendKeyword)))
            {
                MaterialProperty transition = FindProperty("_HeightTransition", properties, false);
                if (transition != null)
                {
                    EditorGUI.indentLevel++;
                    materialEditor.ShaderProperty(transition, "Height Transition");
                    EditorGUI.indentLevel--;
                }
            }
            KeywordToggle(materialEditor, material, PerPixelNormalKeyword, new GUIContent("Instanced Per-pixel Normal", "Sample the terrain normal map per pixel when the terrain draws instanced."));
            EditorGUILayout.HelpBox("Layer normal and mask maps follow the terrain's layers in its Paint Texture tool.", MessageType.None);
            EditorGUILayout.Space();
            materialEditor.RenderQueueField();
            materialEditor.EnableInstancingField();
        }

        // The layer UI is Unity's own; drawing it is the moment the layers' maps are known.
        public bool OnTerrainLayerGUI(TerrainLayer terrainLayer, Terrain terrain)
        {
            ApplyLayerKeywords(terrain);
            return false;
        }

        internal static void ApplyLayerKeywords(Terrain terrain)
        {
            Material material = terrain.materialTemplate;
            if (material == null || terrain.terrainData == null)
            {
                return;
            }
            bool normal = false;
            bool mask = false;
            foreach (TerrainLayer layer in terrain.terrainData.terrainLayers)
            {
                if (layer != null)
                {
                    normal |= layer.normalMapTexture != null;
                    mask |= layer.maskMapTexture != null;
                }
            }
            var normalKeyword = new LocalKeyword(material.shader, NormalMapKeyword);
            var maskKeyword = new LocalKeyword(material.shader, MaskMapKeyword);
            if (material.IsKeywordEnabled(normalKeyword) == normal && material.IsKeywordEnabled(maskKeyword) == mask)
            {
                return;
            }
            Undo.RecordObject(material, "Terrain Layer Keywords");
            material.SetKeyword(normalKeyword, normal);
            material.SetKeyword(maskKeyword, mask);
        }

        private static void KeywordToggle(MaterialEditor materialEditor, Material material, string name, GUIContent label)
        {
            var keyword = new LocalKeyword(material.shader, name);
            bool enabled = material.IsKeywordEnabled(keyword);
            bool next = EditorGUILayout.Toggle(label, enabled);
            if (next == enabled)
            {
                return;
            }
            Undo.RecordObjects(materialEditor.targets, label.text);
            foreach (Object target in materialEditor.targets)
            {
                if (target is Material edited)
                {
                    edited.SetKeyword(new LocalKeyword(edited.shader, name), next);
                }
            }
        }
    }
}
