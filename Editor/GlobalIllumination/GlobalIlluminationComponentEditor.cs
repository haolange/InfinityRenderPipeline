using UnityEditor;
using UnityEngine;
using InfinityTech.Component;

namespace InfinityTech.Rendering.GlobalIllumination.Editor
{
    [CustomEditor(typeof(GlobalIlluminationComponent))]
    [CanEditMultipleObjects]
    internal sealed class GlobalIlluminationComponentEditor : UnityEditor.Editor
    {
        public override void OnInspectorGUI()
        {
            DrawDefaultInspector();
            EditorGUILayout.Space();
            EGlobalIlluminationProfile profile = GlobalIlluminationBakeRunner.ResolveActiveProfile();
            using (new EditorGUI.DisabledScope(!GlobalIlluminationBakeRunner.canBake))
            {
                if (GUILayout.Button($"Bake ({profile})"))
                {
                    foreach (Object target in targets)
                    {
                        GlobalIlluminationBakeRunner.Enqueue((GlobalIlluminationComponent)target, profile);
                    }
                }
            }
        }

        private void OnSceneGUI()
        {
            var volume = (GlobalIlluminationComponent)target;
            Bounds bounds = volume.ResolveBounds();
            Handles.color = new Color(1.0f, 0.8f, 0.3f, 0.8f);
            Handles.DrawWireCube(bounds.center, bounds.size);
        }
    }
}
