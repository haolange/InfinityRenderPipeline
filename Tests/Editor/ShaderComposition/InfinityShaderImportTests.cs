using System.IO;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using InfinityTech.Rendering.ShaderComposition;
using InfinityTech.Rendering.ShaderComposition.Editor;

namespace InfinityTech.Rendering.Pipeline.Tests
{
    // The Editor import of every composed shader of the package (InfinityShaderImporter): the generated ShaderLab compiles
    // without a message, the shader is the asset's main object under the stable "MainAsset" identifier that materials
    // reference, and the Editor's compiler produces exactly the reviewed snapshot.
    public class InfinityShaderImportTests
    {
        private const string PackageRoot = "Packages/com.infinity.render-pipeline";
        // The local file identifier Unity derives from the "MainAsset" identifier (the one Shader Graph's main shader has).
        private const long MainAssetFileID = -6465566751694194690;

        // Package paths of every .infinityshader, enumerated like the snapshot writer does.
        private static string[] ComposedShaders()
        {
            string root = Path.GetFullPath(PackageRoot);
            var files = CompositionSnapshotWriter.ShaderFiles(root);
            var paths = new string[files.Count];
            for (int index = 0; index < files.Count; ++index)
            {
                paths[index] = PackageRoot + "/" + Path.GetRelativePath(root, files[index]).Replace('\\', '/');
            }
            return paths;
        }

        [Test]
        public void EveryComposedShader_ImportsWithoutMessages()
        {
            string[] paths = ComposedShaders();
            Assert.Greater(paths.Length, 0, "The package has composed shaders.");
            foreach (string path in paths)
            {
                var shader = AssetDatabase.LoadMainAssetAtPath(path) as Shader;
                Assert.IsNotNull(shader, path);
                Assert.IsFalse(shader.name.StartsWith("Hidden/InfinityPipeline/CompositionError/"), path + " failed to compose.");
                Assert.IsFalse(ShaderUtil.ShaderHasError(shader), path);
                Assert.AreEqual(0, ShaderUtil.GetShaderMessageCount(shader), path);
                Assert.IsTrue(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(shader, out string _, out long localID), path);
                Assert.AreEqual(MainAssetFileID, localID, path);
                Assert.IsNotNull(InfinityShaderImporter.LoadSchema(shader), path + " has no material schema.");
            }
        }

        [Test]
        public void EditorCompilerOutput_MatchesTheSnapshot()
        {
            foreach (string path in ComposedShaders())
            {
                TextAsset generated = InfinityShaderImporter.LoadGenerated(path);
                Assert.IsNotNull(generated, path);
                string snapshotPath = Path.Combine(Path.GetFullPath(PackageRoot), CompositionSnapshotWriter.SnapshotFolder,
                    Path.GetFileNameWithoutExtension(path) + ".shader");
                Assert.IsTrue(File.Exists(snapshotPath), snapshotPath);
                string snapshot = CompositionSnapshot.Normalize(File.ReadAllText(snapshotPath));
                // The snapshot is the header, a blank line, then the generated text.
                int body = snapshot.IndexOf("\n\n", System.StringComparison.Ordinal);
                Assert.Greater(body, 0, snapshotPath);
                Assert.AreEqual(snapshot.Substring(body + 2), CompositionSnapshot.Normalize(generated.text), path);
            }
        }
    }
}
