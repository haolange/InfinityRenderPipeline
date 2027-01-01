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
| Mesh pipeline, CPU Direct and GPU Indirect | Image 2026-12-04 | Tests | PlayMode since `c659cd7f` on GPU Indirect and on Windows. Windows on `c659cd7f`: caster query and churn grid missed their budgets and churn allocated 1,089 bytes per frame against 0; not measured again since the caster cache was split. Count, allocate and write job times. Cause of a Burst `NullReferenceException` in `MeshStateAllocateCore`, of "A CPU draw list outgrew its record-time instance capacity" and of one SIGBUS in the source Editor (2026-12-05). Cause of moving-camera frames that differed between runs (2026-11-21). Bounds that shrink under `Dynamic` mobility |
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
| Render graph | Static (B1-5); Tests | Image 2027-01-02 `72c8f755`; RenderDoc 2026-12-04 | Failed submit, Metal memoryless, Play cull, B1-5 open below |

### Players

| | Metal | Direct3D 12 | Open |
|---|---|---|---|
| Mono player, Release and Development, Scene_Spazon | Image 2026-11-17 | — | `Checked` and `Debug` managed-code variants, which replaced the Development gate on 2026-12-05. No IL2CPP player is recorded. Any player since the composition shaders |

## Profiling

2027-01-02 Unity 6000.7.1f1 Win DX12 RTX 5090 Scene_Spazon_Dynamic。Game ± Scene View，静止、移动。预热后每视图 3×100，共 1800 次 Render 含 NativeSubmit 均零 GC。CPU 137 项，两线程各 10 条独立路径，60 项计时无重名。GI 与相机平级，186 事件无歧义。1072 次重绘树稳定，Draw/Dispatch 保持折叠。退出后三帧颜色、深度、运动正常，次帧历史恢复。双相机 360 事件，GI 一份。Metal/Vulkan/Player 待验。

## GPU time

No per-feature GPU time: Metal reports whole encoders, `ProfilerRecorder` returned 0 in Editor, Windows unmeasured.

| Frame | Metal, Apple M3 Max | Against | Method |
|---|---|---|---|
| Scene_Spazon, 1698×1750, 2026-11-27 `760e55a7` | 14.05 ms | 14.06 ms on `46139510`, compute deferred | Native encoder trace, median of four windows |

## Open across features

- Batches 1-5 DX12 (Unity `6000.7.1f1`, RTX 5090, `Scene_Spazon_Dynamic`, 2027-01-02, `72c8f755`): `static_check.py` 0/0; 0 compile/shader/runtime errors; EditMode 270/270 (`RenderGraph*` 152/152 incl. `DependencyCompleteness_PerturbationModes_ProduceIdenticalGpuOutputs`, `DeclaredProducers_SitImmediatelyBeforeTheirOwnConsumerGroup`, `GpuLists_EachRecordTheirOwnProducer_BeforeTheirConsumer`, 5 regression tests; 9 suites 118/118); 5 probes `Inl_RecordRG`=`Inl_CompileRG`=`Inl_ExecuteRG`=`Frame.NativeSubmit`=1 (`Camera.ProcessLights`=2 dual-cam), `nativeSubmitAllocationsMean`=0, `frameAllocationsMean`=0/0/0 static & dual-cam; clean Game View. Round 3 `44c8db48`: Frame Debugger 186/186 replay, `InfinityRenderGraphViewer` (64 passes, 6 async, 42 reordered, 2 scopes, 35 seg, 278 deps, 234 res, 98176 KiB). Open (P8): Vulkan/Metal/D3D11; no PlayMode asm; side-by-side `SceneView` (shared tab); multi-cam capture (probe only); moving `frameAllocationsMean` `0.6/0.52/0.36`, `0.16/0.16/0.12` (64/96/160B `RGBuilder.UpdateResource` `List<int>` growth on `resourceCreateList`/`resourceReleaseList`); SSR/SSGI-vs-Shadow async A/B & non-async check; `Tools/TextureViews.py` lacks `encoding='utf-8'`; audit `ContactShadowPass`→`LightLoopInputs.Bind` unused `INFINITY_LIGHT_COOKIES`.
- Static caster image check (Quality>Shadowmask, baked Mixed point): Static Shadow Caster & lightmapped caster both cast (`Light.lightShadowCasterMode`).
- DXC, FXC and Vulkan compile checks (last DXC: 2026-12-06).
- `test_static_check.py` on Windows: 5 path/symlink fails (2026-12-06).

## Out of scope

Hardware RT outside UnifiedRayTracing, DoF, motion blur, other new post effects, XR, MSAA, DRS.
