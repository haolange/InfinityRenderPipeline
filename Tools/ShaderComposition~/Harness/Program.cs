using System;
using System.IO;
using System.Linq;
using InfinityTech.Rendering.ShaderComposition;

// Runs the composition compiler without Unity: "test" runs the NUnit tests, "snapshot" rewrites
// Tests/Editor/ShaderComposition/Snapshots~ and "check" fails when a snapshot differs from the compiler output.
internal static class Program
{
    private static int Main(string[] arguments)
    {
        string mode = arguments.Length > 0 ? arguments[0] : "test";
        switch (mode)
        {
            case "test":
                // The console report is the result; no TestResult.xml lands in the working directory.
                return new NUnitLite.AutoRun(typeof(Program).Assembly).Execute(arguments.Skip(1).Append("--noresult").ToArray());
            case "snapshot":
                return CompositionSnapshotWriter.Run(FindRepository(), true, Console.Out, Console.Error) == 0 ? 0 : 1;
            case "check":
                return CompositionSnapshotWriter.Run(FindRepository(), false, Console.Out, Console.Error) == 0 ? 0 : 1;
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
}
