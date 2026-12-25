using System.Collections.Generic;
using UnityEngine;
using UnityEditor;
using UnityEditor.SceneManagement;
using InfinityTech.Rendering.Editor;
using InfinityTech.Rendering.MeshPipeline;
using InfinityTech.Rendering.MeshPipeline.Editor;

namespace InfinityTech.Component.Editor
{
    [CanEditMultipleObjects]
    [CustomEditor(typeof(MeshComponent))]
    public class MeshComponentEditor : UnityEditor.Editor
    {
        private const string FoldoutPrefix = "InfinityRP.Mesh.Foldout.";

        private SerializedProperty m_Mobility;
        private SerializedProperty m_Asset;
        private SerializedProperty m_Materials;
        private SerializedProperty m_CastShadow;
        private SerializedProperty m_ReceiveShadow;
        private SerializedProperty m_AffectIndirectLighting;
        private SerializedProperty m_Visible;
        private SerializedProperty m_RenderingLayer;
        private SerializedProperty m_RenderPriority;
        private SerializedProperty m_MotionVector;
        // Inspector-only source of the explicit "create from Mesh" action; never serialized.
        private Mesh m_SourceMesh;

        private readonly List<Material> m_UniqueMaterials = new List<Material>();
        private readonly List<MaterialEditor> m_MaterialEditors = new List<MaterialEditor>();
        private GUIContent[] m_MaterialLabels = System.Array.Empty<GUIContent>();
        private int m_PreviewMaterialIndex;

        private void OnEnable()
        {
            m_Mobility = serializedObject.FindProperty("mobility");
            m_Asset = serializedObject.FindProperty("asset");
            m_Materials = serializedObject.FindProperty("materials");
            m_CastShadow = serializedObject.FindProperty("castShadow");
            m_ReceiveShadow = serializedObject.FindProperty("receiveShadow");
            m_AffectIndirectLighting = serializedObject.FindProperty("affectIndirectLighting");
            m_Visible = serializedObject.FindProperty("visible");
            m_RenderingLayer = serializedObject.FindProperty("renderingLayer");
            m_RenderPriority = serializedObject.FindProperty("renderPriority");
            m_MotionVector = serializedObject.FindProperty("motionVector");
            SyncMaterialEditors();
        }

        private void OnDisable()
        {
            ClearMaterialEditors();
        }

        public override void OnInspectorGUI()
        {
            serializedObject.Update();

            #region State
            if (InfinityInspectorGUI.BeginFoldout(FoldoutPrefix + "State", "State"))
            {
                EditorGUILayout.PropertyField(m_Mobility, new GUIContent("Mobility"));
            }
            InfinityInspectorGUI.EndFoldout();
            #endregion

            #region Mesh
            if (InfinityInspectorGUI.BeginFoldout(FoldoutPrefix + "Mesh", "Mesh"))
            {
                EditorGUI.BeginChangeCheck();
                EditorGUILayout.PropertyField(m_Asset, new GUIContent("Mesh Asset"));
                // Assigning an asset copies its default materials once; the component's materials stay the authority.
                if (EditorGUI.EndChangeCheck() && m_Asset.objectReferenceValue is MeshAsset assigned)
                {
                    CopyMaterials(assigned);
                }
                if (m_Asset.objectReferenceValue == null && !m_Asset.hasMultipleDifferentValues && !serializedObject.isEditingMultipleObjects)
                    DrawCreateFromMesh();
                EditorGUILayout.PropertyField(m_Materials, new GUIContent("Materials"), true);
            }
            InfinityInspectorGUI.EndFoldout();
            #endregion

            #region Lighting
            if (InfinityInspectorGUI.BeginFoldout(FoldoutPrefix + "Lighting", "Lighting"))
            {
                EditorGUILayout.PropertyField(m_CastShadow, new GUIContent("Cast Shadow"));
                EditorGUILayout.PropertyField(m_ReceiveShadow, new GUIContent("Receive Shadow"));
                // Global illumination uses static geometry only.
                EditorGUILayout.PropertyField(m_AffectIndirectLighting, new GUIContent("Affect Indirect",
                    "A static mesh is baked into global illumination (bounce and shadow); a moving mesh that also casts shadows occludes its light visibility at run time."));
            }
            InfinityInspectorGUI.EndFoldout();
            #endregion

            #region Rendering
            if (InfinityInspectorGUI.BeginFoldout(FoldoutPrefix + "Rendering", "Rendering"))
            {
                EditorGUILayout.PropertyField(m_Visible, new GUIContent("Visible"));
                EditorGUILayout.PropertyField(m_RenderingLayer, new GUIContent("Rendering Layer"));
                EditorGUILayout.PropertyField(m_RenderPriority, new GUIContent("Render Priority"));
                EditorGUILayout.PropertyField(m_MotionVector, new GUIContent("Motion Vector"));
            }
            InfinityInspectorGUI.EndFoldout();
            #endregion

            serializedObject.ApplyModifiedProperties();

            SyncMaterialEditors();
            DrawMaterialInspectors();
        }

        public override bool HasPreviewGUI()
        {
            SyncMaterialEditors();
            MaterialEditor active = ActiveMaterialEditor();
            return active != null && active.HasPreviewGUI();
        }

        public override GUIContent GetPreviewTitle()
        {
            MaterialEditor active = ActiveMaterialEditor();
            return active != null ? active.GetPreviewTitle() : base.GetPreviewTitle();
        }

        public override void OnPreviewSettings()
        {
            if (m_MaterialEditors.Count > 1 && m_MaterialLabels.Length == m_MaterialEditors.Count)
            {
                m_PreviewMaterialIndex = EditorGUILayout.Popup(m_PreviewMaterialIndex, m_MaterialLabels, EditorStyles.toolbarPopup, GUILayout.MaxWidth(160));
            }
            MaterialEditor active = ActiveMaterialEditor();
            if (active != null)
            {
                active.OnPreviewSettings();
            }
        }

        public override void OnInteractivePreviewGUI(Rect r, GUIStyle background)
        {
            MaterialEditor active = ActiveMaterialEditor();
            if (active != null)
            {
                active.OnInteractivePreviewGUI(r, background);
            }
        }

        public override void ReloadPreviewInstances()
        {
            for (int i = 0; i < m_MaterialEditors.Count; ++i)
            {
                if (m_MaterialEditors[i] != null)
                {
                    m_MaterialEditors[i].ReloadPreviewInstances();
                }
            }
        }

        private MaterialEditor ActiveMaterialEditor()
        {
            if (m_MaterialEditors.Count == 0)
            {
                return null;
            }
            m_PreviewMaterialIndex = Mathf.Clamp(m_PreviewMaterialIndex, 0, m_MaterialEditors.Count - 1);
            return m_MaterialEditors[m_PreviewMaterialIndex];
        }

        private void SyncMaterialEditors()
        {
            m_UniqueMaterials.Clear();
            Object[] selection = targets;
            if (selection != null)
            {
                for (int t = 0; t < selection.Length; ++t)
                {
                    if (!(selection[t] is MeshComponent component))
                    {
                        continue;
                    }
                    System.ReadOnlySpan<Material> slots = component.Materials;
                    for (int s = 0; s < slots.Length; ++s)
                    {
                        Material material = slots[s];
                        if (material != null && !m_UniqueMaterials.Contains(material))
                        {
                            m_UniqueMaterials.Add(material);
                        }
                    }
                }
            }

            if (MatchesMaterialCache())
            {
                return;
            }

            ClearMaterialEditors();
            int count = m_UniqueMaterials.Count;
            if (count == 0)
            {
                m_MaterialLabels = System.Array.Empty<GUIContent>();
                m_PreviewMaterialIndex = 0;
                return;
            }

            m_MaterialLabels = new GUIContent[count];
            for (int i = 0; i < count; ++i)
            {
                Material material = m_UniqueMaterials[i];
                var editor = CreateEditor(material) as MaterialEditor;
                m_MaterialEditors.Add(editor);
                m_MaterialLabels[i] = new GUIContent(material.name);
            }
            m_PreviewMaterialIndex = Mathf.Clamp(m_PreviewMaterialIndex, 0, m_MaterialEditors.Count - 1);
        }

        private bool MatchesMaterialCache()
        {
            if (m_UniqueMaterials.Count != m_MaterialEditors.Count)
            {
                return false;
            }
            for (int i = 0; i < m_UniqueMaterials.Count; ++i)
            {
                MaterialEditor editor = m_MaterialEditors[i];
                if (editor == null || editor.target != m_UniqueMaterials[i])
                {
                    return false;
                }
            }
            return true;
        }

        private void ClearMaterialEditors()
        {
            for (int i = 0; i < m_MaterialEditors.Count; ++i)
            {
                if (m_MaterialEditors[i] != null)
                {
                    DestroyImmediate(m_MaterialEditors[i]);
                }
            }
            m_MaterialEditors.Clear();
            m_MaterialLabels = System.Array.Empty<GUIContent>();
        }

        private void DrawMaterialInspectors()
        {
            for (int i = 0; i < m_MaterialEditors.Count; ++i)
            {
                MaterialEditor editor = m_MaterialEditors[i];
                if (editor == null || editor.target == null)
                {
                    continue;
                }
                editor.DrawHeader();
                bool notEditable = (editor.target.hideFlags & HideFlags.NotEditable) != 0;
                using (new EditorGUI.DisabledScope(notEditable))
                {
                    if (editor.isVisible)
                    {
                        editor.OnInspectorGUI();
                    }
                }
            }
        }

        private void CopyMaterials(MeshAsset source)
        {
            System.ReadOnlySpan<Material> defaults = source.Materials;
            m_Materials.arraySize = defaults.Length;
            for (int i = 0; i < defaults.Length; ++i)
            {
                m_Materials.GetArrayElementAtIndex(i).objectReferenceValue = defaults[i];
            }
        }

        /// <summary>
        /// Explicit action: the shared one-level asset of a Mesh, created with this component's materials when it does not
        /// exist, is assigned without changing the materials. CreateAsset is the only file write.
        /// </summary>
        private void DrawCreateFromMesh()
        {
            m_SourceMesh = (Mesh)EditorGUILayout.ObjectField(new GUIContent("Create MeshAsset from Mesh"), m_SourceMesh, typeof(Mesh), false);
            using (new EditorGUI.DisabledScope(m_SourceMesh == null))
            {
                if (!GUILayout.Button("Create MeshAsset"))
                {
                    return;
                }
                try
                {
                    MeshAsset created = MeshAssetBuilder.GetOrCreateSingleLevel(m_SourceMesh, ((MeshComponent)target).Materials, out _);
                    m_Asset.objectReferenceValue = created;
                    m_SourceMesh = null;
                }
                catch (System.InvalidOperationException error)
                {
                    Debug.LogError(error.Message, target);
                }
            }
        }

        [MenuItem("GameObject/3D Object/Infinity/MeshEntity", false, -1000)]
        public static void CreatePrimitiveEntity(MenuCommand menuCommand)
        {
            GameObject MeshEntity = new GameObject("MeshEntity");
            MeshEntity.AddComponent<MeshComponent>();
            GameObjectUtility.SetParentAndAlign(MeshEntity, menuCommand.context as GameObject);
            StageUtility.PlaceGameObjectInCurrentStage(MeshEntity);
            GameObjectUtility.EnsureUniqueNameForSibling(MeshEntity);
            Undo.RegisterCreatedObjectUndo(MeshEntity, "Create " + MeshEntity.name);
            Selection.activeObject = MeshEntity;
        }
    }
}
