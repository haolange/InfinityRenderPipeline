# Feature status

This page states how far each feature is verified today. It is the only document that does; the others describe design and use. The dated sections it replaced are kept unchanged in the [log up to 2026-12-23](../../Record/History/FeatureStatus-log-2026-12-23.md) and the [global illumination log](../../Record/History/FeatureStatus-log-global-illumination-2026-12-22.md).

## How to read and update it

| Level | Meaning |
|---|---|
| `Static` | The static gate passes. No Editor compiled it. |
| `Compiles` | An Editor compiled its C# and shaders on that API. |
| `Tests` | Its EditMode tests pass in the last full run of that API (next section). |
| `Image` | A captured frame that shows the feature was inspected and accepted on that API. |

- A cell holds the highest level reached, with the date and, where one was recorded, the commit. To see what changed since, run `git log <commit>.. -- <path>`.
- A new result replaces its cell; it never adds a section. A later failure replaces an earlier pass. Remove an `Open` entry in the change that closes it.
- Write only what a run showed. A result on one API says nothing about another; `—` means nothing was recorded.
- Run details belong in the commit message. Write a report in `Docs~/Record/History` only when someone will cite its numbers.

## Last full EditMode run

| API | Machine | Date | Commit | Passed | Failed | Skipped |
|---|---|---|---|---:|---:|---:|
| Metal | Apple M3 Max | 2026-12-10 | `9a13e95` | 1,234 | 0 | 1 |
| Direct3D 12 | RTX 5090 | 2026-12-11 | not recorded | 1,233 | 3 | 0 |
| Vulkan | — | — | — | — | — | — |

- The Metal skip is `RenderGraphQueueGpuTests.CrossQueueHazardsAndPhysicalReuse_PreserveValues`: that device exposes no async compute.
- The Direct3D 12 failures are numeric and fail in every run there: `ColorOutputGpuTests.NativeLinearRec2020_ConvertsPrimariesAndPreservesPaperWhite` (1.791156 for 1.79119 ± 3e-5) and both cases of `LightAngularGpuTests.PackedCone_UsesSmoothAngularWindowOnGpu` (0.56934 for 0.5625).
- GPU tests that wait for a readback can time out while the Windows Editor is in the background; they pass when its views repaint.

No feature has run on Vulkan, so the tables have no Vulkan column; the first result adds one.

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
| `InfinityAdditionalLightData` as the only light | Static | Static | The image of each light type is unchanged. `Tools/AssetUpgrade~` on the Example project, a second Apply without changes. `Tests/Editor/Fixtures/LightInspector.prefab` still holds the old fields |
| Global Illumination: bake, solver, visibility, runtime transport, reflections | Static | Static | Everything a run shows: the checks named in the global illumination log, first a baked volume, then Synthesize Pages. Existing bakes need a new bake |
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
| Render Graph Viewer | Image 2026-10-23 | Tests | |
| Material conversion | Image 2026-10-23 | Tests | Only part of the 17 registered converters was exercised |
| Image regression tool | Image 2026-10-23 | Tests | A run since the capture shaders moved to Global Settings |
| Render graph | Tests | Tests; native passes checked in RenderDoc 2026-12-04 | Recovery from a failed native submit. Memoryless attachments on Metal. A Play frame that culls a pass |

### Players

| | Metal | Direct3D 12 | Open |
|---|---|---|---|
| Mono player, Release and Development, Scene_Spazon | Image 2026-11-17 | — | `Checked` and `Debug` managed-code variants, which replaced the Development gate on 2026-12-05. No IL2CPP player is recorded. Any player since the composition shaders |

## GPU time

No feature has a GPU time of its own. Metal reports whole encoders, `ProfilerRecorder` returned zero for the pass markers in the Editor, and Windows was not measured.

| Frame | Metal, Apple M3 Max | Against | Method |
|---|---|---|---|
| Scene_Spazon, 1698×1750, 2026-11-27 `760e55a7` | 14.05 ms | 14.06 ms on `46139510`, compute deferred | Native encoder trace, median of four windows |

## Open across features

- The merge of the global illumination branch, 2026-12-25: nothing of it was compiled in an Editor.
- Everything since the last full runs, in particular 2026-12-23: Editor compile and domain reload after the access modifiers (`b25664e`), a full EditMode run, `unity command global` against the changed CLI descriptions and `infinity_reload_status`. The mobility and transform-version fixes of 2026-12-24 and their tests, `MeshMotionHistoryTests.MobilityChange_OfAnUnmovedEntity_PublishesNoVersion`, `MeshMotionHistoryTests.FailedVersionAllocation_KeepsThePendingVersion` and `MeshComponentRegistrationTests.TurningStatic_TakesThePoseOfTheSameFrame`, have not been compiled. Neither has the static caster fix of 2026-12-25 with `NativeLightingContractTests.StaticShadowsComeFromTheBakeOnlyWithABakedVisibilitySlot`. Its image check, in Quality > Shadowmask mode with a baked Mixed point light: a renderer marked Static Shadow Caster casts its shadow, and so does a lightmapped renderer without that mark; if the second does not, Unity's culling drops it (`Light.lightShadowCasterMode`).
- DXC, FXC and Vulkan shader compile checks. The last DXC run is 2026-12-06.
- `test_static_check.py` on Windows: five path-separator and symlink failures on 2026-12-06, not run there since.
- Windows: single-event payloads in the Frame Debugger export, and a capture of the Editor window.

## Out of scope

Hardware ray tracing outside UnifiedRayTracing, depth of field, motion blur, other new post effects, XR, MSAA,
and dynamic resolution scaling.
