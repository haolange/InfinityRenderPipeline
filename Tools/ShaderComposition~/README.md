# Offline composition harness

Runs the engine-free composition compiler (`Editor/ShaderComposition/Core`) without Unity. Unity does not import this folder.

| Command (from the repository root) | Effect |
|---|---|
| `dotnet build Tools/ShaderComposition~/Core/Core.csproj` | Compiles the compiler against .NET Standard 2.1 and C# 9, the API and language Unity offers. |
| `dotnet run --project Tools/ShaderComposition~/Harness -- test` | Runs `Tests/Editor/ShaderComposition/Core` with NUnitLite. |
| `dotnet run --project Tools/ShaderComposition~/Harness -- snapshot` | Rewrites `Tests/Editor/ShaderComposition/Snapshots~` from every `.infinityshader` in the package. |
| `dotnet run --project Tools/ShaderComposition~/Harness -- check` | Fails when a snapshot differs from the compiler output or has no source. |

A snapshot is the generated ShaderLab with a header: the compiler source hash and the hash of every composition input. `Tools/StaticCheck/static_check.py` recomputes both without running the compiler.
