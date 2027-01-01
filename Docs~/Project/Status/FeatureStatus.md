# Feature status

Verification status for each feature. Older logs: [2026-12-23](../../Record/History/FeatureStatus-log-2026-12-23.md), [GI](../../Record/History/FeatureStatus-log-global-illumination-2026-12-22.md).

## How to read and update it

| Level | Meaning |
|---|---|
| `Static` | Static gate passes; no Editor compile. |
| `Compiles` | Editor compiled C# and shaders on that API. |
| `Tests` | EditMode tests pass in last full run (below). |
| `Image` | Captured frame inspected and accepted on that API. |

- Cell = highest level, date, optional commit (`git log <commit>.. -- <path>`). Replace cells on new results; drop closed `Open` items.
- Record only observed runs; `—` = unrecorded. Details go in commits; `Docs~/Record/History` only when cited.

## Last full EditMode run

| API | Machine | Date | Commit | Passed | Failed | Skipped |
|---|---|---|---|---:|---:|---:|
| Metal | Apple M3 Max | 2026-12-28 | `83fa7462` | 1,529 | 3 | 2 |
| Direct3D 12 | RTX 5090 | 2026-12-11 | not recorded | 1,233 | 3 | 0 |
| Vulkan | — | — | — | — | — | — |

- Metal: 3 `ValidationFixtureSaveTests` fail only from an unrelated dirty Addressables asset (pass once cleared). 2 skips lack URT hardware backend or async compute.
- D3D12 numeric failures (every run): `ColorOutputGpuTests.NativeLinearRec2020_ConvertsPrimariesAndPreservesPaperWhite` (1.791156 vs 1.79119±3e-5) and `LightAngularGpuTests.PackedCone_UsesSmoothAngularWindowOnGpu` ×2 (0.56934 vs 0.5625).
- Readback GPU tests may time out when Windows Editor is backgrounded; pass when repainted.

No Vulkan runs recorded yet (no Vulkan column).

## Features

### Geometry and materials

| Feature | Metal | Direct3D 12 | Open |
|---|---|---|---|
| Mesh pipeline, CPU Direct and GPU Indirect | Image 2026-12-04 | Tests | PlayMode (`c659cd7f`, GPU Indirect/Win); `c659cd7f` Win caster/churn missed budgets & churn alloc 1,089 B/f (unretested post-split); job times; Burst NRE (`MeshStateAllocateCore`), CPU list overflow, 1 SIGBUS (2026-12-05); moving-cam diff (2026-11-21); shrinking `Dynamic` bounds |
| Mesh terrain | — | — | In development: no pass draws it |
| Native terrain | Image 2026-11-27 | Image 2026-12-06 | |
| Wind | Tests | Image 2026-12-06 | |
| Infinity Shader compiler and importer | Tests | Tests; clean-`Library` import 2026-12-06 | Reimport of every composition at compiler version 6 |
| Material library: Surface presets, LayeredSurface, Hair, Skin, Unlit | Tests | Image 2026-12-06, without Unlit | |
| Shader Graph Lit, Unlit and Decal | Image 2026-10-23 | Image 2026-12-06 | |
| Shading lookup tables | Tests | Tests | |
| Translucent T0, T1 and T2 | Image 2026-10-23 | Image 2026-12-06 | |

### Lighting

| Feature | Metal | Direct3D 12 | Open |
|---|---|---|---|
| GBuffer, raster deferred and forward shading | Image 2026-11-27 `760e55a7` | Image 2026-12-06 | |
| Decals: DBuffer, GBuffer and clustered | Image 2026-12-09 `a27ddee4` | Image 2026-12-06 | |
| Light shapes, units and Inspector | Image 2026-11-25 | Tests, two failures | HDRP window comparison. Prefab partial Apply and Revert, reentrant Undo rollback, Undo of the first Scene handle edit. Half-ULP decoding of `RG16F` normals |
| `InfinityAdditionalLightData` as the only light | Static | Static | Per-light images; `Tools/AssetUpgrade~` idempotent Apply; `Tests/Editor/Fixtures/LightInspector.prefab` holds old fields |
| Global Illumination: bake, solver, visibility, runtime transport, reflections | Image 2026-12-28 `83fa7462`: GI 259/259; five Standard payload 5 fixtures, Shadow Map; held occluder in Edit and Play | Image 2026-12-29 仅反射：`Scene_Spazon_Dynamic` 固定机位 A/B、SSR 开关对照、光场补偿与共墙 GPU 测试。其他项 Static | Hardware RT transport and owner matching, other checks in the GI log, explicit Graphics Settings migration |
| Lightmapper delegate | Image 2026-10-23 | — | |
| Light cookies and IES | Image 2026-11-15 `10d2360` | Tests | |
| Clustered light list | Image 2026-11-17 | Tests | |
| Cascade and local shadows | Image 2026-12-09 `49d1943a` | Tests | Shadow shapes in both halves of a rectangular atlas |
| Contact shadows | Image 2026-11-17 | Tests | |
| Analytic shadows and occlusion | Tests | Tests | An image with an occluder in view |
| Reflection probes | Image 2026-11-15 `10d2360` | Tests | Cause of the historical purple or black output, in Shader Graph frames too; not reproduced since |
| Raster reflection volumes | Tests | Image 2026-12-06, judged by values | |
| Sky light | Tests | Tests | An accepted image, since 2026-12-10 with the exact, about 2.6× dimmer sky ambient |
| Atmosphere tables and sky lighting | Image 2026-11-17 | Tests | |
| Volumetric fog | Image 2026-11-28 | Tests | |
| Volumetric clouds | Tests | Tests | An accepted image of a visible cloud; the captures so far prove only finite, nonempty output |
| Baked lighting: lightmaps, shadowmask, probes, LPPV, APV | Image 2026-10-26 | Tests | Meta pass with terrain holes |

### Screen space, ray tracing and temporal

| Feature | Metal | Direct3D 12 | Open |
|---|---|---|---|
| GTAO | Image 2026-11-26 | Image 2026-12-03 | |
| Frame-scope graph and ray tracing scene tables | Static | Static | RTAO unchanged on both backends. A fetched triangle matches its hit |
| Ray-traced ambient occlusion | Image 2026-12-09 `49d1943a` | Image 2026-12-11 | Metal: SpeedTree reimport. An editable `.asset` mesh stays byte-identical after it is registered and the project saved. Shader load in a player |
| SSR | Image 2026-11-26 | Image 2026-12-03 | |
| SSGI | Image 2026-12-09 `a27ddee4` | Image 2026-12-03 | |
| Screen-space subsurface scattering | Image 2026-11-26 | Tests | |
| Temporal reconstruction: Native, STP, FSR, SGSR | Image, recorded 2026-11-29 | Image 2026-12-01, FSR only | More shimmer at lower SGSR quality, reported and not confirmed |

### Output, debugging and tools

| Feature | Metal | Direct3D 12 | Open |
|---|---|---|---|
| Exposure, bloom, color grading and film | Image 2026-11-17 | Tests | Vignette and film grain each on its own |
| Present, HDR output and UI overlay | Image 2026-10-25, internal XDR | Tests, one failure | Photometric accuracy. HDR on any other display or swapchain |
| Scene view upscaling | Image 2026-12-09 `49d1943a` | Image 2026-12-10 `0bbbf1e` | Gizmo occlusion and picking while upscaled, continuous resize, independent histories and previews, mip-bias appearance |
| Scene view wireframe | Image 2026-12-10 `4337c4e` | Image 2026-12-10 `0bbbf1e` | |
| Debug views and Rendering Debugger | Image 2026-11-26 | Image 2026-12-01, SSR and SSGI views only | |
| Render Graph Viewer | Static; Image 2026-10-23 | Image 2027-01-02 `44c8db48` | Non-DX12 unified viewer |
| Material conversion | Image 2026-10-23 | Tests | Only part of 17 converters run |
| Image regression tool | Image 2026-10-23 | Tests | Run since capture shaders moved |
| Render graph | Static (B1-5); Tests | Image 2027-01-02 `feb14bfc`; RenderDoc 2026-12-04 | Failed submit, Metal memoryless, Play cull, B1-5 open below |

### Players

| | Metal | Direct3D 12 | Open |
|---|---|---|---|
| Mono player, Release and Development, Scene_Spazon | Image 2026-11-17 | — | `Checked` and `Debug` managed-code variants, which replaced the Development gate on 2026-12-05. No IL2CPP player is recorded. Any player since the composition shaders |

## Profiling

2027-01-02 Unity 6000.7.1f1 Win DX12 RTX 5090 Scene_Spazon_Dynamic。RenderGraph 159、ReflectionProbe 23 项通过。GI 8 + MainCamera 178，RP 6→5，RP 1 合并深度恢复、GBuffer、物体运动。6 个 Async 仍早于阴影，时序金字塔 2→13。Game 静止各 300 帧 CPU ms 调度 0.0867→0.0886，编译 0.4096→0.4062，执行 0.8610→0.7493。预热后静止、移动，单 Game 各 300、同开各 Game 300 + SceneView 600，2400 Render 含 NativeSubmit 零 GC。1918 次重绘树与逻辑帧稳定，退出三帧颜色、深度、运动正常，次帧历史恢复。此前 CPU 137 项，两线程各 10 路，60 项计时无重名，Draw/Dispatch 折叠保持，双相机 360 事件 GI 一份。Metal/Vulkan/Player 待验。

## GPU time

No per-feature GPU time: Metal reports whole encoders, `ProfilerRecorder` returned 0 in Editor, Windows unmeasured.

| Frame | Metal, Apple M3 Max | Against | Method |
|---|---|---|---|
| Scene_Spazon, 1698×1750, 2026-11-27 `760e55a7` | 14.05 ms | 14.06 ms on `46139510`, compute deferred | Native encoder trace, median of four windows |

## Open across features

- Batches 1-5 DX12 (`6000.7.1f1`, RTX 5090, `Scene_Spazon_Dynamic`, 2027-01-02, `feb14bfc`): Win GBK `static_check.py` 0/0, `unittest` 78 OK (skipped=1 symlink); 0 compile/shader/runtime errors; EditMode 273/273 unique (`RenderGraph*` 155/155 incl. `AsyncComputeOverride_False_DisablesHoisting_AndCannotForceUnsupportedAsync`, `LightLoopInputs_IncludeCookiesFalse_OmitsCookieReadEdges`, bg timeout on `CrossQueueHazardsAndPhysicalReuse_PreserveValues` passed on repaint; 9 suites 118/118); async ON/OFF A/B (300f ea): 6/6 hoisted (GTAO 34→30, SSR 41→31, SSGI 42→32) before `RasterCascadeShadow` (40→42), `100.53` vs `111.82 MB` (-10.76 MiB), +0.42 ms `ExecuteRG` / +0.08 ms `CompileRG` / +0.09 ms `NativeSubmit` CPU, `0/0/0` `GC.Alloc`, ON/OFF/ON 0 fence errors; active `ComputeContactShadow` (`idx=30`, `decl=35`, `seg=14`, 0 cookie edges); `GameView`+floating `SceneView` 50/50/50 calls, `0/0/0` `GC.Alloc`, dock kept; R5 `f1daa6f0`: dual-cam split capture (`1/1/1/1`, `0/0/0`). R3 `44c8db48`: Frame Debugger 186/186, `InfinityRenderGraphViewer` (64 pass, 6 async, 42 reordered, 2 scope, 35 seg, 278 dep, 234 res). Open (P8): Metal, Vulkan (host `1.4.341` ready, untested), D3D11, Player (needs user approval), standalone GPU async-overlap timing (Editor `gpuFrameTime` ~0.029 ms), no PlayMode asm.
- Static caster check (Quality>Shadowmask, Mixed point): Static Shadow Caster & lightmapped caster both cast (`Light.lightShadowCasterMode`).
- DXC, FXC, Vulkan compile checks (last DXC: 2026-12-06).
- `test_static_check.py` Win GBK (`feb14bfc`): 78 OK (skipped=1 symlink priv; 0 fail/err).

## Out of scope

Hardware RT outside UnifiedRayTracing, DoF, motion blur, other new post effects, XR, MSAA, DRS.
