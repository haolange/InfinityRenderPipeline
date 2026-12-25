using System;
using UnityEditor;
using UnityEngine;

namespace InfinityTech.Rendering.Pipeline.Editor
{
    /// <summary>
    /// Importing a ModelImporter asset, or an asset whose main object is a Mesh, updates its Mesh objects in place. The
    /// ray-tracing environment registers its instances again in the next sync so the acceleration structure rebuilds their
    /// geometry; no asset is changed. Meshes from other importers, or stored as subassets of other assets, are not detected.
    /// </summary>
    internal sealed class MeshImportNotifier : AssetPostprocessor
    {
        private static void OnPostprocessAllAssets(string[] importedAssets, string[] deletedAssets, string[] movedAssets, string[] movedFromAssetPaths)
        {
            foreach (string path in importedAssets)
            {
                Type mainType = AssetDatabase.GetMainAssetTypeAtPath(path);
                if (mainType == typeof(Mesh) || (mainType == typeof(GameObject) && AssetImporter.GetAtPath(path) is ModelImporter))
                {
                    InfinityRayTracingEnvironment.NotifyMeshesImported();
                    return;
                }
            }
        }
    }
}
