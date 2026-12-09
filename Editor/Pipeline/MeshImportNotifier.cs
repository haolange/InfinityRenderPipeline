using UnityEditor;
using UnityEngine;

namespace InfinityTech.Rendering.Pipeline.Editor
{
    /// <summary>
    /// A model or mesh asset import rewrites its Mesh objects in place. The ray-tracing environment registers its instances
    /// again in the next sync so the acceleration structure rebuilds their geometry; no asset is changed.
    /// </summary>
    sealed class MeshImportNotifier : AssetPostprocessor
    {
        static void OnPostprocessAllAssets(string[] importedAssets, string[] deletedAssets, string[] movedAssets, string[] movedFromAssetPaths)
        {
            foreach (string path in importedAssets)
            {
                if (AssetImporter.GetAtPath(path) is ModelImporter || AssetDatabase.GetMainAssetTypeAtPath(path) == typeof(Mesh))
                {
                    InfinityRayTracingEnvironment.NotifyMeshesImported();
                    return;
                }
            }
        }
    }
}
