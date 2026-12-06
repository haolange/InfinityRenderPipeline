using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using InfinityTech.Rendering.ShaderComposition;

// Runs the composition compiler without Unity: "test" runs the NUnit tests, "snapshot" rewrites
// Tests/Editor/ShaderComposition/Snapshots~ and "check" fails when a snapshot differs from the compiler output.
internal static class Program
{
    private const string k_PackagePrefix = "Packages/com.infinity.render-pipeline/";
    private const string k_SnapshotFolder = "Tests/Editor/ShaderComposition/Snapshots~";
    private const string k_CompilerFolder = "Editor/ShaderComposition/Core";

    // Reads package paths from the repository checkout.
    private sealed class RepositorySourceProvider : ICompositionSourceProvider
    {
        private readonly string m_Repository;

        internal RepositorySourceProvider(string repository)
        {
            m_Repository = repository;
        }

        public bool TryRead(string path, out string text)
        {
            text = null;
            if (!path.StartsWith(k_PackagePrefix, StringComparison.Ordinal))
            {
                return false;
            }
            string physical = Path.Combine(m_Repository, path.Substring(k_PackagePrefix.Length));
            if (!File.Exists(physical))
            {
                return false;
            }
            text = File.ReadAllText(physical);
            return true;
        }
    }

    private static int Main(string[] arguments)
    {
        string mode = arguments.Length > 0 ? arguments[0] : "test";
        switch (mode)
        {
            case "test":
                return new NUnitLite.AutoRun(typeof(Program).Assembly).Execute(arguments.Skip(1).ToArray());
            case "snapshot":
                return RunSnapshots(FindRepository(), true);
            case "check":
                return RunSnapshots(FindRepository(), false);
            default:
                Console.Error.WriteLine("usage: ShaderCompositionHarness [test|snapshot|check]");
                return 2;
        }
    }

    private static string FindRepository()
    {
        string directory = Directory.GetCurrentDirectory();
        while (directory != null)
        {
            string package = Path.Combine(directory, "package.json");
            if (File.Exists(package) && File.ReadAllText(package).Contains("\"com.infinity.render-pipeline\""))
            {
                return directory;
            }
            directory = Path.GetDirectoryName(directory);
        }
        throw new InvalidOperationException("Run the harness inside the com.infinity.render-pipeline repository.");
    }

    private static int RunSnapshots(string repository, bool write)
    {
        var provider = new RepositorySourceProvider(repository);
        string compilerHash = CompilerHash(repository);
        string folder = Path.Combine(repository, k_SnapshotFolder);
        var expected = new HashSet<string>(StringComparer.Ordinal);
        int failures = 0;

        // Compile

        foreach (string file in ShaderFiles(repository))
        {
            string relative = Path.GetRelativePath(repository, file).Replace('\\', '/');
            CompositionResult result = ShaderCompositionCompiler.Compile(k_PackagePrefix + relative, provider);
            foreach (CompositionDiagnostic diagnostic in result.diagnostics)
            {
                Console.Error.WriteLine(diagnostic);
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
                Console.WriteLine("snapshot: " + Path.GetRelativePath(repository, target).Replace('\\', '/'));
                continue;
            }
            if (!File.Exists(target) || CompositionSnapshot.Normalize(File.ReadAllText(target)) != snapshot)
            {
                Console.Error.WriteLine("stale snapshot: " + name);
                failures += 1;
            }
        }

        // Orphans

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
                    Console.WriteLine("removed orphan snapshot: " + name);
                    continue;
                }
                Console.Error.WriteLine("orphan snapshot: " + name);
                failures += 1;
            }
        }
        return failures == 0 ? 0 : 1;
    }

    private static IEnumerable<string> ShaderFiles(string repository)
    {
        var pending = new Stack<string>();
        pending.Push(repository);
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

    private static string CompilerHash(string repository)
    {
        string root = Path.Combine(repository, k_CompilerFolder);
        var sources = new List<KeyValuePair<string, string>>();
        foreach (string file in Directory.GetFiles(root, "*.cs", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(repository, file).Replace('\\', '/');
            sources.Add(new KeyValuePair<string, string>(relative, File.ReadAllText(file)));
        }
        return CompositionSnapshot.CompilerHash(sources);
    }
}
