using System;
using UnityEditor;
using UnityEngine;

namespace InfinityTech.Rendering.Pipeline.Editor
{
    /// <summary>
    /// Importing a model or SpeedTree asset, or an asset whose main object is a Mesh, changes its Mesh objects. The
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
                AssetImporter importer = AssetImporter.GetAtPath(path);
                if (mainType == typeof(Mesh) || (mainType == typeof(GameObject) &&
                    (importer is ModelImporter || importer is SpeedTreeImporter)))
                {
                    InfinityRayTracingEnvironment.NotifyMeshesImported();
                    return;
                }
            }
        }
    }
}
