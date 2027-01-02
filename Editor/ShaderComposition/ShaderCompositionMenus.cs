using System.IO;
using UnityEditor;
using UnityEngine;

namespace InfinityTech.Rendering.ShaderComposition.Editor
{
    // Review commands of composed shaders: open a composition's generated ShaderLab, and write the package's composition
    // snapshots (the same pass as Tools/ShaderComposition~ "snapshot"). Neither saves an asset.
    internal static class ShaderCompositionMenus
    {
        private const string PackagePath = "Packages/com.infinity.render-pipeline";
        private const string GeneratedFolder = "Temp/InfinityShaderComposition";

        [MenuItem("Assets/Infinity/View Generated Shader", true)]
        private static bool CanViewGenerated()
        {
            string path = AssetDatabase.GetAssetPath(Selection.activeObject);
            return path.EndsWith("." + InfinityShaderImporter.Extension, System.StringComparison.OrdinalIgnoreCase);
        }

        // Writes the generated ShaderLab under Temp/ and opens it.
        [MenuItem("Assets/Infinity/View Generated Shader")]
        private static void ViewGenerated()
        {
            string path = AssetDatabase.GetAssetPath(Selection.activeObject);
            TextAsset generated = InfinityShaderImporter.LoadGenerated(path);
            if (generated == null)
            {
                Debug.LogError("InfinityRP: " + path + " has no generated shader; its import failed (see the Console).");
                return;
            }
            Directory.CreateDirectory(GeneratedFolder);
            string file = Path.Combine(GeneratedFolder, Path.GetFileNameWithoutExtension(path) + ".shader");
            File.WriteAllText(file, generated.text);
            EditorUtility.OpenWithDefaultApp(Path.GetFullPath(file));
        }

        [MenuItem("Window/Infinity/Developer Tools/Shaders/Write Composition Snapshots")]
        private static void WriteSnapshotsMenu()
        {
            string summary = WriteSnapshots();
            Debug.Log("InfinityRP: " + summary);
        }

        // Rewrites Tests/Editor/ShaderComposition/Snapshots~ of the package; returns a summary for the menu and the CLI.
        internal static string WriteSnapshots()
        {
            string packageRoot = FileUtil.GetPhysicalPath(PackagePath);
            var output = new StringWriter();
            var errors = new StringWriter();
            int failures = CompositionSnapshotWriter.Run(packageRoot, true, output, errors);
            string text = output.ToString() + errors.ToString();
            return failures == 0 ? "composition snapshots written.\n" + text : failures + " composition(s) failed.\n" + text;
        }
    }
}
