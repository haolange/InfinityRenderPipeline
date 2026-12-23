using System;
using InfinityTech.Component;
using InfinityTech.Rendering.MaterialPipeline;
using UnityEditor;
using UnityEngine;

namespace InfinityTech.Rendering.Pipeline.Editor
{
    /// <summary>
    /// A shader import can renumber or remove passes and kernels, or change a composed shader's routing tags. The pipeline
    /// resolves its kernel and pass tables again, the material routes drop their cached keywords, mesh pass caches resolve
    /// their pass indices again and mesh components validate their materials again in the next frame; no asset is
    /// changed. A composed shader (.infinityshader) is registered so Shader.Find resolves it, as Shader Graph does.
    /// </summary>
    internal sealed class ShaderImportNotifier : AssetPostprocessor
    {
        private static void OnPostprocessAllAssets(string[] importedAssets, string[] deletedAssets, string[] movedAssets, string[] movedFromAssetPaths)
        {
            bool shader = false;
            bool compute = false;
            ClassifyShaders(importedAssets, ref shader, ref compute);
            ClassifyShaders(deletedAssets, ref shader, ref compute);
            ClassifyShaders(movedAssets, ref shader, ref compute);
            ClassifyShaders(movedFromAssetPaths, ref shader, ref compute);
            if (shader || compute)
            {
                InfinityRenderPipelineResources.NotifyShadersImported();
            }
            if (shader)
            {
                RegisterComposedShaders(importedAssets);
                RegisterComposedShaders(movedAssets);
                MaterialRouteUtility.NotifyShadersChanged();
                MeshComponent.NotifyShadersChanged();
            }
        }

        private static void RegisterComposedShaders(string[] paths)
        {
            foreach (string path in paths)
            {
                if (path.EndsWith(".infinityshader", StringComparison.OrdinalIgnoreCase) && AssetDatabase.LoadMainAssetAtPath(path) is Shader composed)
                {
                    ShaderUtil.RegisterShader(composed);
                }
            }
        }

        private static void ClassifyShaders(string[] paths, ref bool shader, ref bool compute)
        {
            foreach (string path in paths)
            {
                shader |= path.EndsWith(".shader", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".shadergraph", StringComparison.OrdinalIgnoreCase)
                    || path.EndsWith(".infinityshader", StringComparison.OrdinalIgnoreCase);
                compute |= path.EndsWith(".compute", StringComparison.OrdinalIgnoreCase);
            }
        }
    }
}
