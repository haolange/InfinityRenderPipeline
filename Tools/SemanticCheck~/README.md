# Semantic check without Unity

`Tools/StaticCheck/static_check.py` and a syntax parse cannot see a call to a renamed method, a missing `using`, an
abstract member a subclass does not implement or a `System.Numerics` vector passed where a Unity one is expected. This tool
compiles every `.cs` file of the package (not `Tools/` or `~` folders) into one Roslyn compilation against the .NET
reference assemblies and a stub of the Unity vector types. Unity and package types stay unresolved, so it reports only what
the repository's own declarations decide:

- a type or namespace the repository declares that a file cannot see (missing `using`),
- an undefined local, parameter or field in a type without a Unity base class,
- a missing member, a wrong argument count or an inaccessible member on a repository type without a Unity base class,
- `RecordFrame` / `RecordCamera` overrides and unimplemented abstract or interface members,
- conversions that involve `System.Numerics` types or only repository and primitive types,
- a .NET type or member that .NET Standard 2.1, the API Unity compiles against, does not have.

| Command (from the repository root) | Effect |
|---|---|
| `dotnet run --project Tools/SemanticCheck~ -- .` | Prints `file:line: CSxxxx message` per finding; exit code 1 when any is reported. |

It is one compilation: assembly boundaries (`internal` across asmdefs) and every Unity or package API are not checked. A
clean run is not a Unity compile; it removes the class of errors above before the Editor sees the change.
