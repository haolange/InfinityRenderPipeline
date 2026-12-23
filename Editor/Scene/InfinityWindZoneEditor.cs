using UnityEditor;
using UnityEngine;
using InfinityTech.Component;

namespace InfinityTech.Component.Editor
{
    // Additional Wind Zone Data: the gust wavelength, and which of the WindZone's settings the pipeline's wind reads. The
    // Scene view shows the gust fronts of a directional zone as lines across its arrow.
    [CanEditMultipleObjects]
    [CustomEditor(typeof(InfinityAdditionalWindZoneData))]
    public sealed class InfinityWindZoneEditor : UnityEditor.Editor
    {
        private static readonly Color s_GustColor = new Color(0.55f, 0.85f, 1.0f, 0.8f);

        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            EditorGUILayout.PropertyField(serializedObject.FindProperty("gustWavelength"), new GUIContent("Gust Wavelength (m)", "Meters between the gust fronts that travel along the wind."));
            serializedObject.ApplyModifiedProperties();
            EditorGUILayout.HelpBox("The WindZone above sets the mode, radius, main strength, turbulence and pulses. The strongest directional zone and "
                + "the four strongest spherical zones of the scene blow on Surface materials with the Wind feature; any other zone is ignored.", MessageType.None);
        }

        private void OnSceneGUI()
        {
            var data = (InfinityAdditionalWindZoneData)target;
            if (!data.TryGetComponent(out WindZone zone) || zone.mode != WindZoneMode.Directional)
            {
                return;
            }
            Transform transform = zone.transform;
            float wavelength = Mathf.Max(data.gustWavelength, 0.5f);
            using (new Handles.DrawingScope(s_GustColor, Matrix4x4.TRS(transform.position, transform.rotation, Vector3.one)))
            {
                float halfWidth = HandleUtility.GetHandleSize(Vector3.zero) * 2.0f;
                for (int front = 0; front < 3; ++front)
                {
                    float z = front * wavelength;
                    Handles.DrawLine(new Vector3(-halfWidth, 0.0f, z), new Vector3(halfWidth, 0.0f, z));
                }
            }
        }
    }
}
