using System;
using System.Collections.Generic;
using System.IO;

namespace InfinityTech.Rendering.ShaderComposition
{
    // Reads package paths from a package checkout on disk.
    internal sealed class PackageSourceProvider : ICompositionSourceProvider
    {
        internal const string PackagePrefix = "Packages/com.infinity.render-pipeline/";

        private readonly string m_PackageRoot;

        internal PackageSourceProvider(string packageRoot)
        {
            m_PackageRoot = packageRoot;
        }

        public bool TryRead(string path, out string text)
        {
            text = null;
            if (!path.StartsWith(PackagePrefix, StringComparison.Ordinal))
            {
                return false;
            }
            string physical = Path.Combine(m_PackageRoot, path.Substring(PackagePrefix.Length));
            if (!File.Exists(physical))
            {
                return false;
            }
            text = File.ReadAllText(physical);
            return true;
        }
    }

    // Writes or checks the composition snapshots of every .infinityshader in the package (Tests/Editor/ShaderComposition/
    // Snapshots~). The offline harness and the Editor menu run the same pass.
    internal static class CompositionSnapshotWriter
    {
        internal const string SnapshotFolder = "Tests/Editor/ShaderComposition/Snapshots~";
        internal const string CompilerFolder = "Editor/ShaderComposition/Core";

        // Returns the number of failures: compile errors, and in check mode stale, missing or orphan snapshots.
        internal static int Run(string packageRoot, bool write, TextWriter output, TextWriter errors)
        {
            var provider = new PackageSourceProvider(packageRoot);
            string compilerHash = CompilerHash(packageRoot);
            string folder = Path.Combine(packageRoot, SnapshotFolder);
            var expected = new HashSet<string>(StringComparer.Ordinal);
            int failures = 0;

            foreach (string file in ShaderFiles(packageRoot))
            {
                string relative = Path.GetRelativePath(packageRoot, file).Replace('\\', '/');
                CompositionResult result = ShaderCompositionCompiler.Compile(PackageSourceProvider.PackagePrefix + relative, provider);
                foreach (CompositionDiagnostic diagnostic in result.diagnostics)
                {
                    errors.WriteLine(diagnostic);
                }
                if (!result.succeeded)
                {
                    failures += 1;
                    continue;
                }
                string name = Path.GetFileNameWithoutExtension(file) + ".shader";
                expected.Add(name);
                string snapshot = CompositionSnapshot.Format(result, compilerHash);
                string target = Path.Combine(folder, name);
                if (write)
                {
                    Directory.CreateDirectory(folder);
                    File.WriteAllText(target, snapshot);
                    output.WriteLine("snapshot: " + SnapshotFolder + "/" + name);
                    continue;
                }
                if (!File.Exists(target) || CompositionSnapshot.Normalize(File.ReadAllText(target)) != snapshot)
                {
                    errors.WriteLine("stale snapshot: " + name);
                    failures += 1;
                }
            }

            if (Directory.Exists(folder))
            {
                foreach (string existing in Directory.GetFiles(folder, "*.shader"))
                {
                    string name = Path.GetFileName(existing);
                    if (expected.Contains(name))
                    {
                        continue;
                    }
                    if (write)
                    {
                        File.Delete(existing);
                        output.WriteLine("removed orphan snapshot: " + name);
                        continue;
                    }
                    errors.WriteLine("orphan snapshot: " + name);
                    failures += 1;
                }
            }
            return failures;
        }

        // Every .infinityshader of the package, skipping hidden, "~" and build folders, in ordinal order.
        internal static List<string> ShaderFiles(string packageRoot)
        {
            var pending = new Stack<string>();
            pending.Push(packageRoot);
            var files = new List<string>();
            while (pending.Count > 0)
            {
                string directory = pending.Pop();
                foreach (string child in Directory.GetDirectories(directory))
                {
                    string name = Path.GetFileName(child);
                    if (name.StartsWith(".", StringComparison.Ordinal) || name.EndsWith("~", StringComparison.Ordinal) || name == "Library" || name == "obj" || name == "bin")
                    {
                        continue;
                    }
                    pending.Push(child);
                }
                files.AddRange(Directory.GetFiles(directory, "*.infinityshader"));
            }
            files.Sort(StringComparer.Ordinal);
            return files;
        }

        internal static string CompilerHash(string packageRoot)
        {
            string root = Path.Combine(packageRoot, CompilerFolder);
            var sources = new List<KeyValuePair<string, string>>();
            foreach (string file in Directory.GetFiles(root, "*.cs", SearchOption.AllDirectories))
            {
                string relative = Path.GetRelativePath(packageRoot, file).Replace('\\', '/');
                sources.Add(new KeyValuePair<string, string>(relative, File.ReadAllText(file)));
            }
            return CompositionSnapshot.CompilerHash(sources);
        }
    }
}
