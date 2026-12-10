using System.Linq;

// Runs the engine-free global illumination tests with NUnitLite: "test" (the default) runs them all.
internal static class Program
{
    private static int Main(string[] arguments)
    {
        string[] options = arguments.Length > 0 && arguments[0] == "test" ? arguments.Skip(1).ToArray() : arguments;
        // The console report is the result; no TestResult.xml lands in the working directory.
        return new NUnitLite.AutoRun(typeof(Program).Assembly).Execute(options.Append("--noresult").ToArray());
    }
}
