using UnityEditor;
using UnityEngine;
using InfinityTech.Component;

namespace InfinityTech.Rendering.GlobalIllumination.Editor
{
    /// <summary>
    /// Material edits reach global illumination's capture: every published property change of a material asset (Inspector,
    /// Undo, Preset, script through SerializedObject) notifies the module, whose surfels of the owners that draw it capture it
    /// again. Edit rate; a material that is not an asset (created at run time) is notified by its script.
    /// </summary>
    [InitializeOnLoad]
    static class GlobalIlluminationMaterialWatcher
    {
        static GlobalIlluminationMaterialWatcher()
        {
            ObjectChangeEvents.changesPublished += OnChangesPublished;
        }

        static void OnChangesPublished(ref ObjectChangeEventStream stream)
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
                    GlobalIlluminationComponent.NotifyMaterialChanged(AssetDatabase.LoadAssetAtPath<Material>(path));
                }
            }
        }
    }
}
