using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

// A semantic gate without Unity: one compilation of every .cs file of the repository against the .NET reference assemblies
// plus a stub of the Unity vector types. Unity and package types are unresolved (error types, whose follow-on errors Roslyn
// suppresses), so the report keeps only what the repository's own declarations can decide. With --player it compiles as a
// Player build does: no Editor or diagnostics defines, and no Editor or test folder.
if (args.Length < 1)
{
    Console.Error.WriteLine("usage: SemanticCheck <repository root> [--player]");
    return 2;
}
bool player = args.Contains("--player");
var options = new CSharpParseOptions(LanguageVersion.CSharp9, preprocessorSymbols: player
    ? Array.Empty<string>()
    : new[] { "UNITY_EDITOR", "UNITY_ENABLE_CHECKS", "UNITY_INCLUDE_TESTS", "INFINITY_UNITY_CLI" });
string root = args[0];
// A Player build compiles no assembly with define constraints a Player does not define (every constraint here names an
// Editor or test symbol): its folder is left out.
var constrained = player
    ? Directory.EnumerateFiles(root, "*.asmdef", SearchOption.AllDirectories)
        .Where(p => Regex.IsMatch(File.ReadAllText(p), "\"defineConstraints\"\\s*:\\s*\\[\\s*\""))
        .Select(p => Path.GetRelativePath(root, Path.GetDirectoryName(p)).Replace('\\', '/') + "/").ToList()
    : new List<string>();
var trees = new List<SyntaxTree>();
foreach (string path in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
{
    string rel = Path.GetRelativePath(root, path).Replace('\\', '/');
    // Unity imports no folder whose name ends with ~ or starts with a dot (.git, .claude worktrees), and Tools holds no package code.
    if (rel.Contains("/obj/") || rel.Contains("/bin/") || rel.StartsWith("Tools/") || rel.Contains("~/") || rel.StartsWith(".") || rel.Contains("/.")) continue;
    if (player && (rel.StartsWith("Editor/") || rel.StartsWith("Tests/") || rel.Contains("/Editor/") || constrained.Any(folder => rel.StartsWith(folder)))) continue;
    trees.Add(CSharpSyntaxTree.ParseText(File.ReadAllText(path), options, rel));
}
trees.Add(CSharpSyntaxTree.ParseText(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "UnityStubs.cs")), options, "<stubs>"));
string refDir = Path.GetDirectoryName(typeof(object).Assembly.Location);
var references = Directory.EnumerateFiles(refDir, "*.dll").Where(p => { try { System.Reflection.AssemblyName.GetAssemblyName(p); return true; } catch { return false; } })
    .Select(p => (MetadataReference)MetadataReference.CreateFromFile(p)).ToList();
var compilation = CSharpCompilation.Create("Repository", trees, references, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true));

var declared = new HashSet<string>();
var bases = new Dictionary<string, List<string>>();
var stubTypes = new HashSet<string> { "Vector2", "Vector3", "Vector4" };
foreach (SyntaxTree tree in trees)
{
    bool stub = tree.FilePath == "<stubs>";
    foreach (SyntaxNode node in tree.GetRoot().DescendantNodes())
    {
        if (node is BaseTypeDeclarationSyntax type)
        {
            if (stub) continue;
            declared.Add(type.Identifier.Text);
            if (!bases.TryGetValue(type.Identifier.Text, out List<string> list)) bases[type.Identifier.Text] = list = new List<string>();
            if (type.BaseList != null)
                foreach (BaseTypeSyntax b in type.BaseList.Types)
                {
                    string n = b.Type.ToString(); int g = n.IndexOf('<'); if (g >= 0) n = n.Substring(0, g);
                    list.Add(n.Split('.').Last());
                }
        }
        else if (node is DelegateDeclarationSyntax del && !stub) declared.Add(del.Identifier.Text);
    }
}
// A repository type whose base chain leaves the repository (a Unity base class) inherits members this tool cannot see.
var bclBases = new HashSet<string> { "IDisposable", "IEquatable", "IComparable", "IComparer", "IEnumerable", "IEnumerator", "Exception", "Attribute", "IEqualityComparer", "object", "byte", "int", "uint", "ushort", "short", "long", "ulong", "sbyte" };
var opaque = new HashSet<string>();
bool changed = true;
while (changed)
{
    changed = false;
    foreach (KeyValuePair<string, List<string>> pair in bases)
    {
        if (opaque.Contains(pair.Key)) continue;
        if (pair.Value.Any(b => opaque.Contains(b) || (!declared.Contains(b) && !bclBases.Contains(b)))) { opaque.Add(pair.Key); changed = true; }
    }
}
bool Decidable(string quoted)
{
    string n = quoted; int g = n.IndexOf('<'); if (g >= 0) n = n.Substring(0, g);
    n = n.Split('.').Last().TrimEnd('?', ']', '[');
    return declared.Contains(n) && !opaque.Contains(n) && !stubTypes.Contains(n);
}
var memberCodes = new HashSet<string> { "CS1061", "CS0117", "CS1501", "CS7036", "CS0534", "CS0535", "CS0115", "CS0122", "CS0111", "CS0102", "CS0128", "CS0136", "CS0165", "CS0177", "CS0161", "CS1620", "CS1615", "CS0206", "CS8352", "CS8347", "CS8175", "CS1628", "CS0120", "CS0176", "CS0200", "CS0191", "CS0198", "CS1612", "CS0131", "CS0407", "CS0508" };
var typeCodes = new HashSet<string> { "CS0246", "CS0234", "CS0103" };
var conversionCodes = new HashSet<string> { "CS1503", "CS0029", "CS0266", "CS0019", "CS0030", "CS1929" };
int reported = 0;
foreach (Diagnostic d in compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).OrderBy(d => d.Location.SourceTree?.FilePath).ThenBy(d => d.Location.SourceSpan.Start))
{
    string file = d.Location.SourceTree?.FilePath ?? "";
    if (file == "<stubs>") continue;
    string message = d.GetMessage(CultureInfo.InvariantCulture);
    bool keep = false;
    if (typeCodes.Contains(d.Id))
    {
        Match m = Regex.Match(message, @"'([^']+)'");
        string name = m.Success ? m.Groups[1].Value : "";
        int generic = name.IndexOf('<'); if (generic >= 0) name = name.Substring(0, generic);
        keep = declared.Contains(name);
        if (!keep && d.Id == "CS0103" && name.Length > 0 && (char.IsLower(name[0]) || name.StartsWith("m_") || name.StartsWith("s_")))
        {
            // An undefined local, parameter or field: decidable unless the enclosing type inherits from a Unity base.
            SyntaxNode node = d.Location.SourceTree.GetRoot().FindNode(d.Location.SourceSpan);
            bool inOpaque = node.Ancestors().OfType<BaseTypeDeclarationSyntax>().Any(t => opaque.Contains(t.Identifier.Text));
            keep = !inOpaque;
        }
    }
    else if (memberCodes.Contains(d.Id))
    {
        // Member-level errors are decidable when the type they name is the repository's own and has no Unity base.
        Match first = Regex.Match(message, @"'([^']+)'");
        string owner = first.Success ? first.Groups[1].Value : "";
        if (d.Id == "CS7036" || d.Id == "CS1501")
        {
            // 'member' of 'Type.Method(...)' or just the method name: take the type before the last dot of the last quote.
            Match last = Regex.Matches(message, @"'([^']+)'").Cast<Match>().LastOrDefault();
            string sig = last != null ? last.Groups[1].Value : "";
            int paren = sig.IndexOf('('); if (paren >= 0) sig = sig.Substring(0, paren);
            int dot = sig.LastIndexOf('.'); owner = dot >= 0 ? sig.Substring(0, dot) : sig;
        }
        else if (d.Id == "CS0534" || d.Id == "CS0535" || d.Id == "CS0115")
        {
            keep = true;
        }
        keep = keep || Decidable(owner);
    }
    else if (conversionCodes.Contains(d.Id))
    {
        keep = message.Contains("System.Numerics") || (Regex.Matches(message, @"'([^']+)'").Cast<Match>().Count() >= 2
            && Regex.Matches(message, @"'([^']+)'").Cast<Match>().All(q => { string n = q.Groups[1].Value.Split('.').Last().TrimEnd('?', ']', '['); int g = n.IndexOf('<'); if (g >= 0) n = n.Substring(0, g); return declared.Contains(n) || n == "int" || n == "uint" || n == "float" || n == "bool" || n == "string" || n == "ulong" || n == "long" || n == "double" || n == "byte"; }));
    }
    // Unity.Mathematics names are lowercase and unresolved here; Editor/ShaderGraph compiles into Unity's own assembly.
    if (d.Id == "CS0103" && Regex.IsMatch(message, @"'(math|float[234]?(x[234])?|int[234]|uint[234]|bool[234]|quaternion|half[234]?|double[234]?)'")) keep = false;
    if (file.StartsWith("Editor/ShaderGraph/")) keep = false;
    if (d.Id == "CS0115" && !Regex.IsMatch(message, @"Record(Frame|Camera)")) keep = false;
    if (d.Id == "CS0029" && message.EndsWith("to 'bool'")) keep = false;
    if (!keep) continue;
    ++reported;
    FileLinePositionSpan span = d.Location.GetLineSpan();
    Console.WriteLine($"{file}:{span.StartLinePosition.Line + 1}: {d.Id} {message}");
}
// Unity compiles against .NET Standard 2.1, which has less than the runtime this tool runs on: an error that only a compilation
// against it has names an API Unity does not have.
var unityCompilation = compilation.WithReferences(MetadataReference.CreateFromFile(Path.Combine(AppContext.BaseDirectory, "netstandard2.1.dll")));
var known = new HashSet<(string, int, string)>(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)
    .Select(d => (d.Location.SourceTree?.FilePath, d.Location.SourceSpan.Start, d.Id)));
foreach (Diagnostic d in unityCompilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)
    .Where(d => d.Location.SourceTree?.FilePath != "<stubs>" && !known.Contains((d.Location.SourceTree?.FilePath, d.Location.SourceSpan.Start, d.Id))))
{
    ++reported;
    Console.WriteLine($"{d.Location.SourceTree?.FilePath}:{d.Location.GetLineSpan().StartLinePosition.Line + 1}: {d.Id} {d.GetMessage(CultureInfo.InvariantCulture)} (.NET Standard 2.1)");
}
Console.WriteLine($"semantic_check: {trees.Count - 1} files, {reported} error(s)");
return reported == 0 ? 0 : 1;
