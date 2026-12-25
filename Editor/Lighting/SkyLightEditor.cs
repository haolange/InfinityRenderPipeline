using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace InfinityTech.Component.Editor
{
    [CanEditMultipleObjects]
    [CustomEditor(typeof(SkyLight))]
    internal sealed class SkyLightEditor : UnityEditor.Editor
    {
        private SerializedProperty m_SourceMode;
        private SerializedProperty m_Cubemap;
        private SerializedProperty m_Rotation;
        private SerializedProperty m_Tint;
        private SerializedProperty m_DiffuseIntensity;
        private SerializedProperty m_SpecularIntensity;
        private SerializedProperty m_OverrideSkyBackground;
        private SerializedProperty m_BackgroundIntensity;
        private SerializedProperty m_EnableAerialPerspective;
        private SerializedProperty m_Priority;

        private void OnEnable()
        {
            m_SourceMode = serializedObject.FindProperty("sourceMode");
            m_Cubemap = serializedObject.FindProperty("cubemap");
            m_Rotation = serializedObject.FindProperty("rotation");
            m_Tint = serializedObject.FindProperty("tint");
            m_DiffuseIntensity = serializedObject.FindProperty("diffuseIntensity");
            m_SpecularIntensity = serializedObject.FindProperty("specularIntensity");
            m_OverrideSkyBackground = serializedObject.FindProperty("overrideSkyBackground");
            m_BackgroundIntensity = serializedObject.FindProperty("backgroundIntensity");
            m_EnableAerialPerspective = serializedObject.FindProperty("enableAerialPerspective");
            m_Priority = serializedObject.FindProperty("priority");
        }

        public override void OnInspectorGUI()
        {
            serializedObject.Update();

            EditorGUILayout.LabelField("Source", EditorStyles.boldLabel);
            EditorGUILayout.PropertyField(m_SourceMode, new GUIContent("Source Mode"));

            bool isCubemap = m_SourceMode.hasMultipleDifferentValues || m_SourceMode.enumValueIndex == (int)ESkyLightSource.Cubemap;
            if (isCubemap)
            {
                EditorGUILayout.PropertyField(m_Cubemap, new GUIContent("Cubemap"));
                if (!m_Cubemap.hasMultipleDifferentValues && !m_SourceMode.hasMultipleDifferentValues)
                {
                    Texture texture = m_Cubemap.objectReferenceValue as Texture;
                    if (texture == null)
                    {
                        EditorGUILayout.HelpBox("No Cubemap is assigned. Dynamic sky diffuse/specular IBL stays black in Cubemap mode without falling back to Atmosphere.", MessageType.Warning);
                    }
                    else if (texture.dimension != TextureDimension.Cube || texture.width < 8)
                    {
                        EditorGUILayout.HelpBox("Assigned texture must be a Cubemap (TextureDimension.Cube) with resolution >= 8 px.", MessageType.Error);
                    }
                }

                EditorGUILayout.PropertyField(m_Rotation, new GUIContent("Rotation"));
            }

            EditorGUILayout.Space(4.0f);
            EditorGUILayout.LabelField("Indirect Lighting", EditorStyles.boldLabel);
            EditorGUILayout.PropertyField(m_Tint, new GUIContent("Tint"));
            EditorGUILayout.PropertyField(m_DiffuseIntensity, new GUIContent("Diffuse Intensity"));
            EditorGUILayout.PropertyField(m_SpecularIntensity, new GUIContent("Specular Intensity"));

            if (isCubemap)
            {
                EditorGUILayout.Space(4.0f);
                EditorGUILayout.LabelField("Sky Composition", EditorStyles.boldLabel);
                EditorGUILayout.PropertyField(m_OverrideSkyBackground, new GUIContent("Override Sky Background"));
                if (m_OverrideSkyBackground.hasMultipleDifferentValues || m_OverrideSkyBackground.boolValue)
                {
                    EditorGUI.indentLevel++;
                    EditorGUILayout.PropertyField(m_BackgroundIntensity, new GUIContent("Background Intensity"));
                    EditorGUI.indentLevel--;
                }
                EditorGUILayout.PropertyField(m_EnableAerialPerspective, new GUIContent("Enable Aerial Perspective"));
            }

            EditorGUILayout.Space(4.0f);
            EditorGUILayout.LabelField("Streaming", EditorStyles.boldLabel);
            EditorGUILayout.PropertyField(m_Priority, new GUIContent("Priority"));

            serializedObject.ApplyModifiedProperties();
        }
    }
}
