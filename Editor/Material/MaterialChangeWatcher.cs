using UnityEditor;
using UnityEngine;
using InfinityTech.Rendering.MaterialPipeline;

namespace InfinityTech.Rendering.Editor
{
    /// <summary>
    /// Every published property change of a material asset (Inspector, Undo, Preset, a script through SerializedObject)
    /// notifies <see cref="MaterialChanges"/>, which its readers (global illumination's capture, the ray tracing instance
    /// records) read with their own cursors. Edit rate; a material that is not an asset (created at run time) is notified by
    /// its script.
    /// </summary>
    [InitializeOnLoad]
    internal static class MaterialChangeWatcher
    {
        static MaterialChangeWatcher()
        {
            ObjectChangeEvents.changesPublished += OnChangesPublished;
        }

        private static void OnChangesPublished(ref ObjectChangeEventStream stream)
        {
            for (int i = 0; i < stream.length; ++i)
            {
                if (stream.GetEventType(i) != ObjectChangeKind.ChangeAssetObjectProperties)
                {
                    continue;
                }
                stream.GetChangeAssetObjectPropertiesEvent(i, out ChangeAssetObjectPropertiesEventArgs data);
                string path = AssetDatabase.GUIDToAssetPath(data.guid);
                if (path.EndsWith(".mat", System.StringComparison.OrdinalIgnoreCase))
                {
                    MaterialChanges.Notify(AssetDatabase.LoadAssetAtPath<Material>(path));
                }
            }
        }
    }
}
