# Offline global illumination harness

Compiles and tests the engine-free global illumination core (`Runtime/GlobalIllumination/Core`) and the baker core (`Editor/GlobalIllumination/Core`) without Unity. Unity does not import this folder.

| Command (from the repository root) | Effect |
|---|---|
| `dotnet build Tools/GlobalIllumination~/Core/Core.csproj` | Compiles the core against .NET Standard 2.1 and C# 9, the API and language Unity offers. |
| `dotnet build Tools/GlobalIllumination~/Bake/Bake.csproj` | Compiles the baker core the same way, against the core project. |
| `dotnet run --project Tools/GlobalIllumination~/Harness -- test` | Runs `Tests/Editor/GlobalIllumination/Core` and `Tests/Editor/GlobalIllumination/Bake` with NUnitLite. |

The same tests run in the Unity Test Runner as part of `Unity.RenderPipelines.Infinity.Tests`.
