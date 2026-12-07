using System.IO;
using System.Text;
using UnityEditor;
using UnityEditor.AssetImporters;
using UnityEngine;

namespace InfinityTech.Rendering.ShaderComposition.Editor
{
    /// <summary>
    /// Imports an .infinityshaderlib as a text asset, so a composition can depend on it as a source asset.
    /// </summary>
    [ScriptedImporter(1, Extension)]
    internal sealed class InfinityShaderLibraryImporter : ScriptedImporter
    {
        internal const string Extension = "infinityshaderlib";

        public override void OnImportAsset(AssetImportContext ctx)
        {
            var text = new TextAsset(File.ReadAllText(FileUtil.GetPhysicalPath(ctx.assetPath), Encoding.UTF8)) { name = Path.GetFileNameWithoutExtension(ctx.assetPath) };
            ctx.AddObjectToAsset("MainAsset", text);
            ctx.SetMainObject(text);
        }
    }
}
