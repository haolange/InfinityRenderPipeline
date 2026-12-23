using UnityEditor;
using UnityEditor.IMGUI.Controls;
using UnityEngine;
using InfinityTech.Component;
using InfinityTech.Rendering.Decal;
using InfinityTech.Rendering.Editor;

namespace InfinityTech.Component.Editor
{
    // Decal projector inspector: the box is the transform (unit cube), so the size handle edits the scale and keeps the
    // opposite face in place; UVs and angle fade are projector parameters.
    [CanEditMultipleObjects]
    [CustomEditor(typeof(DecalComponent))]
    public sealed class DecalComponentEditor : UnityEditor.Editor
    {
        private const string FoldoutKey = "InfinityRP.Decal.Foldout.";

        private readonly BoxBoundsHandle m_BoxHandle = new BoxBoundsHandle();

        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            if (InfinityInspectorGUI.BeginFoldout(FoldoutKey + "General", "General"))
            {
                Field("drawOrder", "Draw Order");
                Field("executionMode", "Execution Mode");
                DrawClusteredMaterialNotice();
                if (targets.Length == 1)
                {
                    Transform transform = ((DecalComponent)target).transform;
                    EditorGUI.BeginChangeCheck();
                    Vector3 size = EditorGUILayout.Vector3Field(new GUIContent("Size", "Projector box size (the transform scale); projection along -Y."), transform.localScale);
                    if (EditorGUI.EndChangeCheck())
                    {
                        Undo.RecordObject(transform, "Decal Size");
                        transform.localScale = Vector3.Max(size, Vector3.one * 0.001f);
                    }
                }
            }
            InfinityInspectorGUI.EndFoldout();

            if (InfinityInspectorGUI.BeginFoldout(FoldoutKey + "Projection", "Projection"))
            {
                Field("uvScale", "UV Scale");
                Field("uvBias", "UV Bias");
                Field("startAngleFade", "Start Angle Fade");
                Field("endAngleFade", "End Angle Fade");
                Field("renderingLayerMask", "Light Channels");
                EditorGUILayout.HelpBox("A clustered decal affects the surfaces inside the box that share one of its light channels; DBuffer and direct GBuffer decals affect every opaque surface inside the box.", MessageType.None);
            }
            InfinityInspectorGUI.EndFoldout();
            serializedObject.ApplyModifiedProperties();
        }

        // A clustered decal takes its look from an InfinityPipeline/Decal material; any other material fails the camera.
        private void DrawClusteredMaterialNotice()
        {
            foreach (Object item in targets)
            {
                var decal = (DecalComponent)item;
                if (decal.executionMode != EDecalExecutionMode.Clustered || !decal.TryGetComponent(out MeshRenderer meshRenderer))
                {
                    continue;
                }
                Material material = meshRenderer.sharedMaterial;
                string missing = material != null ? DecalContext.MissingLookProperty(material) : "a material";
                if (missing != null)
                {
                    EditorGUILayout.HelpBox($"'{decal.name}' is clustered: its material must be an InfinityPipeline/Decal material (missing {missing}).", MessageType.Error);
                    return;
                }
            }
        }

        private void OnSceneGUI()
        {
            var decal = (DecalComponent)target;
            Transform transform = decal.transform;
            Matrix4x4 frame = Matrix4x4.TRS(transform.position, transform.rotation, Vector3.one);
            using (new Handles.DrawingScope(new Color(1.0f, 0.75f, 0.2f, 1.0f), frame))
            {
                Vector3 size = transform.localScale;
                Handles.DrawLine(Vector3.zero, Vector3.down * size.y * 0.5f);
                m_BoxHandle.center = Vector3.zero;
                m_BoxHandle.size = size;
                EditorGUI.BeginChangeCheck();
                m_BoxHandle.DrawHandle();
                if (EditorGUI.EndChangeCheck())
                {
                    Undo.RecordObject(transform, "Decal Box");
                    transform.position = frame.MultiplyPoint3x4(m_BoxHandle.center);
                    transform.localScale = Vector3.Max(m_BoxHandle.size, Vector3.one * 0.001f);
                }
            }
        }

        private void Field(string name, string label)
        {
            SerializedProperty property = serializedObject.FindProperty(name);
            if (property != null)
            {
                EditorGUILayout.PropertyField(property, new GUIContent(label));
            }
        }
    }
}
