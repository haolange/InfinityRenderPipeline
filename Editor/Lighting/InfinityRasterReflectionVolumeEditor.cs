using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using InfinityTech.Component;

namespace InfinityTech.Component.Editor
{
    // Raster reflection volume: the cube it reflects, its influence and its projection, with the influence, fade band and
    // projection proxy drawn in the Scene view. The transform scales the volume; the projection proxy and capture origin
    // have handles.
    [CanEditMultipleObjects]
    [CustomEditor(typeof(InfinityRasterReflectionVolume))]
    public sealed class InfinityRasterReflectionVolumeEditor : UnityEditor.Editor
    {
        private const string ShaderName = "InfinityPipeline/RasterReflection";
        private static readonly Color s_InfluenceColor = new Color(1.0f, 0.75f, 0.3f, 1.0f);
        private static readonly Color s_BlendColor = new Color(1.0f, 0.75f, 0.3f, 0.35f);
        private static readonly Color s_ProjectionColor = new Color(0.4f, 0.8f, 1.0f, 1.0f);

        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            EditorGUILayout.LabelField("Source", EditorStyles.miniBoldLabel);
            SerializedProperty cubemap = serializedObject.FindProperty("cubemap");
            EditorGUILayout.PropertyField(cubemap, new GUIContent("Cubemap"));
            EditorGUILayout.PropertyField(serializedObject.FindProperty("intensity"), new GUIContent("Intensity"));
            if (!cubemap.hasMultipleDifferentValues && cubemap.objectReferenceValue is Texture texture && texture.dimension != TextureDimension.Cube)
            {
                EditorGUILayout.HelpBox("The texture is not a cube; the volume reflects nothing.", MessageType.Warning);
            }

            EditorGUILayout.Space(4.0f);
            EditorGUILayout.LabelField("Influence", EditorStyles.miniBoldLabel);
            EditorGUILayout.PropertyField(serializedObject.FindProperty("shape"), new GUIContent("Shape"));
            EditorGUILayout.PropertyField(serializedObject.FindProperty("blendDistance"), new GUIContent("Blend Distance (m)"));
            EditorGUILayout.PropertyField(serializedObject.FindProperty("drawOrder"), new GUIContent("Draw Order"));

            EditorGUILayout.Space(4.0f);
            EditorGUILayout.LabelField("Projection", EditorStyles.miniBoldLabel);
            SerializedProperty proxy = serializedObject.FindProperty("projectionProxy");
            EditorGUILayout.PropertyField(proxy, new GUIContent("Projection Proxy", "Auto projects onto the whole box or sphere, fade band included."));
            if (proxy.hasMultipleDifferentValues || proxy.enumValueIndex == (int)EReflectionProjectionProxy.Box)
            {
                EditorGUILayout.PropertyField(serializedObject.FindProperty("projectionBoxExtents"), new GUIContent("Box Extents (m)"));
            }
            if (proxy.hasMultipleDifferentValues || proxy.enumValueIndex == (int)EReflectionProjectionProxy.Sphere)
            {
                EditorGUILayout.PropertyField(serializedObject.FindProperty("projectionSphereRadius"), new GUIContent("Sphere Radius (m)"));
            }
            SerializedProperty customOrigin = serializedObject.FindProperty("useCustomCaptureOrigin");
            EditorGUILayout.PropertyField(customOrigin, new GUIContent("Custom Capture Origin"));
            if (customOrigin.hasMultipleDifferentValues || customOrigin.boolValue)
            {
                EditorGUILayout.PropertyField(serializedObject.FindProperty("captureOriginOffset"), new GUIContent("Capture Offset (m)"));
            }
            serializedObject.ApplyModifiedProperties();

            foreach (Object item in targets)
            {
                var volume = (InfinityRasterReflectionVolume)item;
                if (volume.TryGetComponent(out MeshRenderer meshRenderer) && (meshRenderer.sharedMaterial == null || meshRenderer.sharedMaterial.shader == null
                    || meshRenderer.sharedMaterial.FindPass("RasterReflectionPass") < 0))
                {
                    EditorGUILayout.HelpBox($"'{volume.name}' needs a material with a RasterReflectionPass, such as {ShaderName}.", MessageType.Warning);
                    break;
                }
            }
        }

        private void OnSceneGUI()
        {
            var volume = (InfinityRasterReflectionVolume)target;
            Transform transform = volume.transform;
            Vector3 halfExtents = volume.HalfExtents();
            float smallest = Mathf.Min(halfExtents.x, Mathf.Min(halfExtents.y, halfExtents.z));
            float blend = Mathf.Clamp(volume.blendDistance, 0.0f, smallest);
            Matrix4x4 frame = Matrix4x4.TRS(transform.position, transform.rotation, Vector3.one);

            using (new Handles.DrawingScope(s_InfluenceColor, frame))
            {
                if (volume.shape == EReflectionVolumeShape.Sphere)
                {
                    Handles.RadiusHandle(Quaternion.identity, Vector3.zero, smallest, true);
                }
                else
                {
                    Handles.DrawWireCube(Vector3.zero, halfExtents * 2.0f);
                }
            }
            if (blend > 0.0f)
            {
                using (new Handles.DrawingScope(s_BlendColor, frame))
                {
                    if (volume.shape == EReflectionVolumeShape.Sphere)
                    {
                        Handles.RadiusHandle(Quaternion.identity, Vector3.zero, smallest - blend, true);
                    }
                    else
                    {
                        Handles.DrawWireCube(Vector3.zero, (halfExtents - Vector3.one * blend) * 2.0f);
                    }
                }
            }

            // Each handle writes only its own value, so a sphere radius of 0 (the inscribed sphere) survives other edits.
            using (new Handles.DrawingScope(s_ProjectionColor, frame))
            {
                if (volume.projectionProxy == EReflectionProjectionProxy.Box)
                {
                    Vector3 boxExtents = volume.projectionBoxExtents;
                    Handles.DrawWireCube(Vector3.zero, boxExtents * 2.0f);
                    EditorGUI.BeginChangeCheck();
                    boxExtents = Handles.ScaleHandle(boxExtents, Vector3.zero, Quaternion.identity, HandleUtility.GetHandleSize(Vector3.zero));
                    if (EditorGUI.EndChangeCheck())
                    {
                        Undo.RecordObject(volume, "Raster Reflection Volume Projection Box");
                        volume.projectionBoxExtents = Vector3.Max(boxExtents, new Vector3(0.01f, 0.01f, 0.01f));
                    }
                }
                else if (volume.projectionProxy == EReflectionProjectionProxy.Sphere)
                {
                    EditorGUI.BeginChangeCheck();
                    float sphereRadius = Handles.RadiusHandle(Quaternion.identity, Vector3.zero, volume.projectionSphereRadius > 0.0f ? volume.projectionSphereRadius : smallest);
                    if (EditorGUI.EndChangeCheck())
                    {
                        Undo.RecordObject(volume, "Raster Reflection Volume Projection Sphere");
                        volume.projectionSphereRadius = Mathf.Max(0.0f, sphereRadius);
                    }
                }
                if (volume.useCustomCaptureOrigin)
                {
                    EditorGUI.BeginChangeCheck();
                    Vector3 origin = Handles.PositionHandle(volume.captureOriginOffset, Quaternion.identity);
                    if (EditorGUI.EndChangeCheck())
                    {
                        Undo.RecordObject(volume, "Raster Reflection Volume Capture Origin");
                        volume.captureOriginOffset = origin;
                    }
                }
            }
        }
    }
}
