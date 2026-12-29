# Infinity Render Pipeline — Architecture

This document describes the implementation in this package. Its **Contracts** subsections are normative: they are the invariants each subsystem keeps. When the implementation changes, revise the affected statement. Do not append iteration notes. The text outside Contracts holds what no single file shows: ownership, clocks and order, encodings and constants shared by C# and HLSL, selection rules, and reasons the code cannot state. What one file shows stays in that file, as code or as its comment. Principles, design rules, conventions and the work method are in [AGENTS.md](AGENTS.md). Authoring is in [Docs~/Manual/index.md](Docs~/Manual/index.md). Verification state is in [Docs~/Project/Status/FeatureStatus.md](Docs~/Project/Status/FeatureStatus.md). Archived plans and receipts under [Docs~/Record/History/](Docs~/Record/History) are evidence, not a specification.

## 1. System

The target graphics APIs are Direct3D 12, Vulkan, and Metal. FeatureStatus states which of them have run.

InfinityRP is a Scriptable Render Pipeline in two layers:

| Layer | Owns |
|---|---|
| `InfinityRenderPipelineBase`, the frame | global graphics state and HDR output, the render context, `Render`, camera preparation and culling, graph execution, submission, frame transactions, disposal |
| a derived pipeline, what is recorded | one instance of each of its passes, and the base's two hooks: `RecordFrame` for the work no camera owns, `RecordCamera` for a camera |

A derived pipeline hands the base constructor its `PipelineCapabilities`: the features it records, the producers every camera must produce, whether its graph may use the async compute queue, and its mesh pass table with the entry whose members cast shadows. `InfinityRenderPipeline` records every feature, allows async compute and requires Depth, GBuffer, DeferredShading and Display. `TestRenderPipeline` (`Tests/Editor/`) records depth and presents it. It is the base API's second reader: it is compiled and never instantiated.

Two geometry paths share the frame:

- Native renderers are drawn from Unity `CullingResults` as `RendererList`s, and as shadow lists built from `ShadowDrawingSettings`. Lightmaps, legacy probes, light-probe proxy volumes, shadowmask and motion data are per-object data of those lists. `CameraRendererLists` is the only builder of camera lists. A list is created after pass culling, only for a pass that survived.
- `MeshComponent` instances are entities of `MeshWorld` and are drawn through `RGMeshDrawListHandle` (§7). A mesh component does not discover or modify a `Renderer`.

Unity owns the device, command submission, fences, native culling and the Volume manager. The package owns everything between: the render graph, the physical resource pool, image history, the mesh world and its GPU columns, light records, shadow allocation and the atmosphere profile.

State lives in the context of its clock:

| Context | Lives for | Holds |
|---|---|---|
| `RenderContext` | the pipeline | the services that outlive a frame: resource pool, scene world, render graph, shared caches, Adaptive Probe Volumes, ray tracing, `CameraStateTable`, the pipeline-wide frame transactions (§6). Built in dependency order, disposed in reverse |
| `FrameContext` | one `Render` call | the engine facts read once: scriptable render context, frame number, realtime clock, shadowmask mode |
| `ViewContext` | one camera's recording | the flattened `CameraSetup`, `SceneCullingResults` and `FrameContext` (§4) |

The realtime clock advances in Edit mode and ignores time scale. The frame number does not identify a rendered image: a Game view repaint calls `Render` again with the same number, so capture counts that player frame once.

### Contracts

- The base, in every file that declares it, and `Runtime/Pipeline/Context/` name neither `InfinityRenderPipeline`, its `InfinityMeshPasses`, nor a pass type; the frame reads only the listed pass-domain types (camera culling, the output transform and its decision, shared shader IDs, screen-space mode, and the camera state's combine-LUT cache, temporal color view and shadow and light-loop constant buffers, §16) (`pipelinebase`).
- The root forwards nothing and no subsystem refers back to it. A pass is a class the pipeline constructs once and never names the pipeline or the root: per-camera facts come from `ViewContext`, services and the passes it calls through its constructor (`passroot`). Nothing keeps a `ScriptableRenderContext` past the `Render` call that received it.
- Hot paths are structs and Burst jobs with an explicit `Allocator` (`Persistent`, `TempJob` or `Temp`), chosen by the last reader as AGENTS R17 orders the classes. `unsafe` is limited to native containers and culling jobs. Burst jobs do not capture managed delegates.
- `MeshDrawCommandKey`, `BufferDescriptor` and `TextureDescriptor` use field-level `Equals`; `GetHashCode` only accelerates lookup.
- Filter, grouping and sort are three operations, not one hash. Sort keys saturate each segment to its bit width before packing; silent truncation is not saturation.
- Steady state allocates no managed memory inside `Render`: after warmup, with fixed object counts and a fixed feature set, for stationary and moving objects, and for every camera of a frame, Scene and Game views together. Growth, registration, feature toggles and requested diagnostics are outside that path. The measurement counts `GC.Alloc` per `Render` call and reports it per camera type; an allocation inside a Unity Editor API is Editor-only and is listed in §16 with its call stack.
- A resource the compiled shader variant does not sample is not bound. Reuse does not shorten recording, submission, cancellation or completion ownership.

## 2. Layout

| Path | Assembly | Owns |
|---|---|---|
| `Runtime/` | `Unity.RenderPipelines.Infinity.Runtime` | Pipeline base and the desktop pipeline, passes, mesh and light pipelines, volumes, components |
| `Editor/` | `Unity.RenderPipelines.Infinity.Editor` | Inspectors, menus, Infinity Shader importers, stripper, validation |
| `Editor/Cli/` | `Unity.RenderPipelines.Infinity.Cli.Editor` | Command adapter, compiled only with `INFINITY_UNITY_CLI` (com.unity.pipeline ≥ 0.8.0-exp.1). Command declarations depend only on `Unity.Pipeline.Attributes` from that package |
| `Editor/ShaderComposition/Core/` | `Unity.RenderPipelines.Infinity.ShaderComposition` | Engine-free composition compiler (`noEngineReferences`): parser, resolver, material layout, pass specializer, snapshot hashing |
| `Runtime/GlobalIllumination/Core/` | `Unity.RenderPipelines.Infinity.GlobalIllumination.Core` | Engine-free global illumination core (`noEngineReferences`): records and encodings shared with HLSL, addressing, residency, schedules, the cooked payload layout |
| `Editor/GlobalIllumination/Core/` | `Unity.RenderPipelines.Infinity.GlobalIllumination.Bake` | Engine-free baker and the CPU reference solver (Editor only, `noEngineReferences`) |
| `Runtime/Validation/` | `Unity.RenderPipelines.Infinity.Validation` | Validation scenarios; the assembly constraint is UNITY_EDITOR or UNITY_ENABLE_CHECKS |
| `Editor/ShaderGraph/` | Compiled into `Unity.ShaderGraph.Editor` by one asmref | Shader Graph target only. It refers to Infinity by strings |
| `Shaders/` | `Unity.RenderPipelines.Infinity.Shaders` | HLSL library, compositions (`.infinityshader`, `.infinityshaderlib`), compute shaders |
| `Tests/Editor/` | `Unity.RenderPipelines.Infinity.Tests` | EditMode tests and `TestRenderPipeline` |
| `Tools/` | None | Offline checks, texture-view generation, refresh and capture scripts; `Tools/*~` folders hold offline and one-time tools Unity does not import (the composition and global illumination harnesses, the semantic check that compiles the package's C# without Unity, the asset upgrade) |

A shader's `InfinityPipeline/` name does not follow its file path.

Dependencies in `Runtime/` point down. A directory names only what stands above it in this table, except that `SceneWorld` holds the terrain module. `static_check layering` rejects the upward references its table lists, by namespace:

| Layer | Directories | Note |
|---|---|---|
| neutral types | `Core`, `GlobalIllumination/Core` | geometry, device conventions, entity identity, component registries; the global illumination core is an assembly of its own |
| GPU resources | `GPUResource` | |
| render graph | `RenderGraph` | names no mesh, light or pipeline type; the mesh pipeline attaches as an extension (§5) |
| shared mechanisms | `Spatial`, `Material` | depth-bin and cluster indices shared by lights, probes, decals and analytic occluders; material routing, which tells mesh components of a change through an event |
| mesh mechanism | `Mesh`, except its component | §7 |
| scene types | `Reflection`, `Decal`, `AnalyticShadow`, `Lighting`, `GlobalIllumination`, `Temporal` | below the pipeline; only `Lighting` names the mesh pipeline |
| scene world | `Scene/World` | one module per scene type |
| pipeline | `Pipeline`, `Volume`, `Atmosphere`, `RayTracing`, `Terrain` (in development) | the frame, passes, settings |

### Scene world

`SceneWorld` is the pipeline's derived view of the scene: one module per scene type. A module has a persistent layer derived from that type's component registry, a view layer rebuilt per camera and, where it draws, a graph layer reset with each graph.

| Module | Persistent layer | View layer |
|---|---|---|
| `meshes` (`MeshWorld`) | entities, elements, pass caches, GPU columns | the camera's mesh culling context, views and draw lists (§7) |
| `lights` (`LightModule`) | light table by light entity id, the world light set (§9), cookie atlas, cached local shadow atlas | `LightContext`, rebuilt from the camera's visible lights |
| `probes` (`ProbeModule`) | probe table by `ReflectionProbe` entity id, probe atlas | `ReflectionContext`: admitted, priority-sorted probes, produced cubes (`ReflectionCubeSource`) included, and their clusters |
| `decals` (`DecalModule`) | decal table, the clustered decal texture arrays | `DecalContext`: DBuffer and direct decal counts, clustered decal records |
| `analyticShadows` (`AnalyticShadowModule`) | analytic occluder table | `AnalyticShadowContext`: occluder records and their clusters |
| `skyLights` (`SkyLightModule`) | sky-light table by `SkyLight` entity id | the active sky light: highest `priority`, then lowest entity id |
| `wind` (`WindModule`) | wind zone table by `WindZone` entity id; this frame's wind and the last committed frame's | none: the wind is scene state, the same for every camera |
| `globalIllumination` (`GlobalIlluminationModule`) | volume table by `GlobalIlluminationComponent` entity id, page residency, light visibility runs, the field (§17) | none: the frame-scope graph stages it around the recent viewers |
| `natives` (`NativeRendererTable`) | the loaded scenes' MeshRenderers, synced once per frame while ray tracing or global illumination reads them. An entry carries generation, content, record, pose and material versions, so each reader compares at its own rate | none |
| `terrains` (`TerrainModule`, in development) | terrain table | per-camera section LOD for a component that has a live sector and TerrainData; no pass draws it yet |

- A type's `ComponentRegistry` is the single authority for which components exist. A component registers itself there once per enable. The registry lives as long as the process, like the Unity objects it mirrors, and holds no work aimed at any world, so a new world rebuilds every module from it and a replaced pipeline loses no component.
- Mesh components additionally queue registrations, removals, syncs and static poses on `MeshComponent`. A removal names the world that holds the entity, and only that world applies it.
- `SceneWorld.Update` is one transaction, once per `Render`: every `SceneTable` whose registry changed stages a rebuild, the mesh world applies the structural edits in its own transaction, and only then do the tables publish. A failure rolls every module back and keeps the queued work.


## 3. Configuration

| Concern | Owner |
|---|---|
| Runtime compute shaders, blit material, noise textures, RT shaders | `InfinityRenderPipelineGlobalSettings` containers (`InfinityRenderPipelineRayTracingShaders`, `[ResourcePath]`) |
| Default Volume profile | `InfinityDefaultVolumeProfileSettings` on Global Settings |
| Quality Volume profile, render scale, depth-stencil format, rendering layers, shadows, atmosphere, diffusion profiles, output mode, frame settings, mesh backend | `InfinityRenderPipelineAsset` |
| Per-camera Volume mask and trigger, super-resolution override, frame-setting overrides | `InfinityAdditionalCameraData` |
| Light shape, physical light, shadow settings, cookie, caster layers and Infinity-only light fields | `InfinityAdditionalLightData`, mirrored to the native `Light` (§9) |
| Light bake type and output, indirect multiplier, culling mask | Unity `Light` |
| Scene-level dynamic sky IBL and optional cubemap background | `SkyLight` (`ESkyLightSource { Atmosphere, Cubemap }`) |
| Feature quality parameters | Volume component, resolved through `QualityPresets` unless the level is Custom |
| Debug view | `InfinityDebugDisplaySettings` at runtime. It is not serialized on the pipeline asset |

The base constructor calls `VolumeManager.Initialize` with the default and quality profiles once. Disposal deinitializes that manager and restores `SupportedRenderingFeatures`, `Shader.globalRenderPipeline` and the `GraphicsSettings` flags captured at construction. A second registration of the same profile is not performed. There is no second hardcoded default profile.

The Editor discovers Volume types by reflection. A Player builds its registry from the components present on the global default profile. Pipeline creation rejects an incomplete registry. Optional features record when `VolumeComponent.IsActive()` is true. `overrideState` marks a scene override. It does not enable a feature.

`EQualityLevel` is Low, Medium, High, Ultra or Custom. `Resolve()` returns a settings struct. Custom reads the Volume parameters. Every other level reads the preset table in `Runtime/Pipeline/Quality/`. Passes consume the struct and do not branch on the quality level.

### Contracts

- Default Volume values come only from `InfinityDefaultVolumeProfileSettings`; quality-level values only from the optional asset `qualityVolumeProfile`. A missing Player component type returns null; no hardcoded value replaces it. The default profile includes the required color and exposure components and every consumed optional type.
- Passes read blended components from the camera's `VolumeSnapshot`, captured once after `VolumeManager.Update`; a component missing from the stack throws there, not in a pass. The atmosphere profile is resolved and validated once per camera into `CameraSetup.atmosphere`.
- Required exposure reads the resolved camera stack; `overrideState` does not gate it. Exposure is a multiply before the LUT. Tonemap is None or ACES. Combine LUT has no inactive-component constant fallback.
- A Volume feature exposes `quality` plus its low-level parameters; `Resolve()` returns that feature's settings struct. Atmosphere, deferred shading and temporal anti-aliasing are not Volume features.
- Runtime resources live only in Global Settings `IRenderPipelineResources` containers with `[ResourcePath]`. The pipeline asset never references runtime shaders; its material fields are optional overrides for objects created from the GameObject menu.
- A missing required resource fails at record or setup. `ResolveDefaultVolumeProfile` throws when the Global Settings slot is empty. There is no `Resources.Load`.
- Capture diagnostics shaders live in the optional `InfinityRenderPipelineCaptureShaders` container (pipeline construction requires the shader, texture and material containers, not this one or the ray-tracing one; Unity does not add a container type to an existing asset, so the Wizard's Global settings Fix adds it explicitly, marked dirty and not saved); `CaptureShadersStripper` removes it from players built without Development, and a capture request then fails while the pipeline runs.
- Player shader stripping lives in `Editor/Material/`.
- Debug state is runtime and owned by `InfinityDebugDisplaySettings`; `debugView` is not serialized on the pipeline asset. A debugger control exists only with a consumer.
- Apart from `qualityVolumeProfile`, the pipeline reads its asset only through `InfinityRenderPipelineAsset.Settings`, one snapshot taken at construction and normalized once (clamps, cascade ratios, resolved shadow filter, and `PipelineConfigurationResolver.Evaluate` producing `EffectivePipelineConfiguration` from `DeviceCapabilitySnapshot`, with per-field statuses surfaced in the Inspector and Rendering Debugger).
- The opaque color formats are fixed (§8); the authored depth-stencil format falls back to the other stencil format with a platform-override status. A device without a required color format or any stencil depth format, or more than 15 diffusion profiles, is a blocking conflict: the pipeline constructor throws `NotSupportedException` with its reason and the shader stripper reports it.
- An Inspector edit recreates the pipeline through `RenderPipelineAsset.OnValidate`. Runtime code never writes the asset; Editor tools edit it through `SerializedProperty`.

## 4. Camera frame

`Render` updates the scene once (§2, §7), runs the frame-scope graph, then runs each camera through four stages, then submits. Each stage returns an immutable result that the later ones read.

| Stage | Settles | Result |
|---|---|---|
| `PrepareCamera` | every decision that needs no culling: render policy, frame settings, temporal backend, dimensions, history reset, volumes, atmosphere, camera uniforms, output transform, and the features they request | `CameraSetup` |
| `CullCamera` | Unity camera setup and culling, the mesh culling context, the scene modules' view layers with their atlas slots, and the features that depend on what is visible | `SceneCullingResults` |
| `RecordCamera` | the derived pipeline's passes, recorded from the `ViewContext`. Its command buffer takes constants uploaded ahead of the graph. The base then checks the required producers | the recorded graph |
| execute | the graph compiles and queues its segments (§5) | work on the GPU queues |

**Frame scope.** `RecordFrame(in FrameScopeContext, CommandBuffer)` records the work no camera owns, the ray tracing scene and global illumination (§17), into the render context's graph, which runs before the first camera when it holds a pass. `FrameScopeContext` names no camera, only the call's viewers (`ViewInterestPoint`: Game and Scene view cameras, not previews or probe faces). A failed frame-scope graph rolls back like a camera's, and the cameras render from the state published before it; a failed queue submission aborts the frame.

**Features.** `FrameFeatureSet` decides twice what a camera records: `ResolveFrame` before culling, from settings, volumes and what the kernels support, and `ResolveContent` after the lights, probes and decals are built. `SceneColorKeys` follow from the result: the graph keys of the opaque, fogged, resolved and display scene color. A writer registers its own key, and a reader asks for a stage, not for the texture registered last.

**Camera classes.** `CameraRenderPolicy` maps the camera type to `Full` (Game and Scene view), `Preview` or `Capture` (probe faces), and feature gating reads the policy, not the camera type. The class also selects the default frame settings. A preview evaluates no physical atmosphere: `PreviewEnvironmentSource` picks a cubemap or the studio gradient, and `ComputeAtmosphericLUT` prefilters it into the same graph keys the atmosphere uses, so surface shaders need no extra variant.

### Recording order

The desktop pipeline records in this order. The graph keeps it, apart from declared producers (§5).

| Step | Passes | Conditions and reasons |
|---|---|---|
| Frame constants | uploads of light, analytic occluder, cookie, probe and decal data; `ComputeCombineLuts`, `ComputeAtmosphericLUT`, `ComputeShadingLookup`, `ComputeTemporalColorPyramid` | They read nothing this frame rasterizes, so async work can overlap all of the geometry. Cached tables record only when their inputs changed |
| Geometry | `RasterDepth`, the second occlusion stage, `RasterDBuffer`, `RasterGBuffer`, `RasterDirectDecals`, `RasterMotion` | Decals are drawn against the prepass depth, before and after the GBuffer (§9) |
| Depth-derived | `ComputeHiZ`, `ComputeHalfResDownsample`, `ComputeLightTileMask`, ray-traced or ground-truth occlusion, `ComputeContactShadow` | The tile mask needs a visible local light |
| Shadows | `CullShadowCasterSplits`, `RasterCascadeShadow`, `RasterLocalShadow`, `ComputeShadowMoments` | One Unity caster-culling call covers all splits. The shadow passes cull their own light views, so the camera's occluder never reaches a caster |
| Lighting | SSR, SSGI, `RasterReflections`, `RasterDeferredShading`, `RasterEmissive`, `RasterForward`, `RasterSubsurfaceScattering`, `ComputeAtmosphericSkyAndFog` | SSR and SSGI need no shadow; ahead of the shadows they would run inside the shadow window on a device without async compute. Later passes load the opaque scene color that deferred shading writes |
| Translucency | `RasterTranslucentDepth`, clouds, fog, `ComputeFogComposite`, T0, `ComputeColorPyramid`, T1, T2 | §12. Without fog and clouds the opaque scene color is the fogged one |
| Resolve and output | `ComputeTemporalReconstruction`, then `RecordCameraOutput`: post processing, debug view, Editor overlays, overlay UI, final encoding | §13 |

Async compute is a request: it takes the async queue only when the pipeline allows it and the device has one. The early Hi-Z, subsurface scattering, temporal resolve and post processing stay on the graphics queue, because their inputs are the raster work around them.

### Two-stage occlusion

A temporal camera culls its main view in two stages when its mesh depth pass draws indirectly, its Hi-Z history is valid and the previous frame's transforms were accepted. Three views refine one frustum view:

| View | Tests | Drawn by |
|---|---|---|
| depth | the previous frame's Hi-Z; an entity that moved since then stays visible | `RasterDepth` |
| main | the Hi-Z of that depth | every later camera pass, except the Editor display depth, which redraws the other two lists |
| recovery | nothing: what the main view sees and the depth view left out | `RasterDepthRecovery` |

Any other camera uses the frustum view for all three and skips the second stage.

### Failure

A camera that throws while it prepares, culls, records or executes rolls its own state back (§6), and the frame goes on with the next camera, unless a queue submission failed: that ends the camera loop. Work the queues already accepted is submitted in both cases, because it cannot be recalled. `Render` rethrows the first exception after submission.

### Contracts

- The passes' compute kernels (index and thread-group size), compute local keywords and blit shader pass indices are resolved once into `PipelineKernels` and `BlitShaderPasses` when `InfinityRenderPipelineResources` loads, and again in the first frame after an Editor import of a shader or compute shader. `FeatureRegistry` evaluates each feature's kernels and textures at that moment; per camera it adds only the pipeline's feature mask and temporal, diffusion-profile and RTAO support.
- Every blit pass and the kernels in `RequireUngatedKernels` are required: resolution throws. Capture kernels resolve at the same moment, and a missing one fails only a capture that needs it. Mesh and transform-version kernels resolve with the object that dispatches them.
- Passes read `PipelineKernels` and `BlitShaderPasses` at record time through the `InfinityRenderPipelineResources` they receive, never a stored copy, so a re-resolution reaches every pass.
- Volume, asset and dependency configuration run before culling. Recording that depends on visible lights and probes is decided after `LightContext.Build`; the DBuffer is requested before culling, from the scene's decal count.
- Every camera requests the pipeline's `PipelineCapabilities.requiredProducers`. Resources that cannot support one fail whenever they resolve, after a shader import included, and the base throws after recording when a camera did not produce one or active `EFrameFeature.TemporalReconstruction`.
- A feature outside `PipelineCapabilities.features` does not record and reports "This pipeline does not record it."; RTAO is ready only in a pipeline that records it.
- A camera that records motion declares `DepthTextureMode.MotionVectors` once; the pipeline does not rewrite the flag every frame.
- A pass decides whether an optional input exists from the feature set (or the producer's own allocator state, as for shadow moments) and reads it with `QueryTexture`, which throws when the producer did not register it. It never infers a producer from whether a resource happens to be registered; `TryQueryTexture` remains only for debug views and for the reactive mask: a translucent stage adopts the one an earlier stage created, and the temporal resolve reads it when any stage did.
- Per-camera inputs reach a pass only through `ViewContext`, taken by `in` and never stored; no pipeline field holds the active camera.
- A pass reads the frame number, `cameraUniform.rawFrameIndex` (for per-camera temporal and noise progression even when EditMode `Time.frameCount` is frozen), `cameraUniform.deltaTime` (the realtime since this camera's last committed frame; a rolled-back frame folds into the next interval and a camera's first frame uses 1/60 s), the shadowmask mode and the light context from it, never from `Time`, `QualitySettings` or the scene world.
- `CameraFrameState.CommitFrame` commits extensions against `cameraUniform.rawFrameIndex`.
- Camera matrices live in the `ViewUniform` constant buffer (`Shaders/Library/ViewUniform.hlsl`, GPU-RECORD `ViewUniform`), which declares only constants some shader reads: the matrices, each under the name of its exact variant, the depth parameters (near, far, orthographic, reversed Z), the current and previous TAA jitter in sampled UV, `View_TemporalParameters` carrying the O(1) per-camera surface texture mip bias (`ViewTemporalMipBias()`), and the sky light's tint and rotation (`View_SkyLightDiffuse`, `View_SkyLightSpecular`).
- `CameraFrameState` owns one `UniformBuffer<ViewUniform>` per camera; `CameraUniform.SetUniformData` writes it once before culling and binds it globally, so raster and compute passes, async ones included, read the same values and no pass copies a camera matrix.
- Compute shaders read the camera position and forward from these matrices (`ViewPositionWS`, `ViewForwardWS`) and the projection kind from the depth parameters (`ViewIsOrthographic`); no pass uploads a camera vector, depth parameter or jitter, except the temporal backends, whose reference code takes its own constants, contact shadow, whose record carries its own depth parameters, and the Editor display depth, which binds an unjittered copy of `ViewUniform`.
- Raster shaders read the engine's `_WorldSpaceCameraPos` from `SetupCameraProperties`.
- `LightingCameraState` holds five more per-camera records: shadow (`ShadowUniform`, in `ShadowSampling.hlsl`), light loop (`LightLoopUniform`, in `Lighting/LightLoopUniform.hlsl`), reflection, decal and analytic shadow. Each is a `UniformBuffer<T>` bound under its type name and written once into the camera command buffer at the start of the desktop `RecordCamera`, after `CullCamera` built the lights; resource bindings stay with `ShadowInputs` and `LightLoopInputs`, and no pass sets a shadow or light-loop scalar. The graph joins the async queue at its end, so a later camera's upload never overtakes a reader.
- Shadow casters project with `_ShadowCasterViewProj`, which the shadow passes set per cascade or local face; they never touch camera constants.
- The UnifiedRayTracing occlusion shader receives its matrix through the backend's binding calls.
- A missing volume or a disabled optional feature skips recording; so does an optional feature whose kernel is missing, with its reason in the Rendering Debugger.
- A pass that records trusts the tables: it neither looks a kernel up by name nor checks it again; only the temporal backends assert theirs. Lighting, active temporal anti-aliasing and display throw at record when their contract is broken. Execute never contains `if (shader == null) return`.
- History copies of previous-color effects sit after the independent raster window. A graphics transfer immediately after an async producer joins that producer.

## 5. Render graph

`RGBuilder` records the passes and resources of one graph, a camera's or the frame scope's (§4), then compiles and executes them on a `ScriptableRenderContext`. It names neither the pipeline nor a type of the mesh pipeline. Passes run in recorded order: compile only places declared passes, drops unused ones and groups the rest.

### Passes and handles

- A texture or buffer handle carries the generation of its slot, and every lookup checks it, so a handle kept from an earlier graph is rejected.
- Importing one physical texture or buffer twice gives one identity. Importing a texture again with another logical view throws.
- The four pass handles (`RGTransferPassHandle`, `RGComputePassHandle`, `RGRayTracingPassHandle`, `RGRasterPassHandle`) wrap one `RGPass<T>`. An operation that one kind cannot perform is missing from its handle, so declaring a color attachment on a compute pass does not compile. One handle type would find that only at run time.
- Attachments are declared at record time. The encoders have no `SetRenderTarget`.
- A pass is dropped when nothing live reads anything it writes; its own `Load` of a target counts as a read. It stays when it calls `EnablePassCulling(false)`, writes an imported resource or writes nothing. A producer whose imported target matters only to readers in the same graph gives that up with `KeepImportedWritesLocal`, as the mesh producers do.
- Work the core does not model attaches as the builder's one `IRGGraphExtension`; mesh draw lists are it (`Runtime/Mesh/Graph/`). Compile calls it after culling, so it prepares only what a live pass uses. A pass stores the extension's IDs, and the core does not interpret them.

### Declared passes

`DeclareComputePass` and `DeclareTransferPass` record a pass outside the sequence; the mesh producers use them. Compile inserts it after the passes that write its inputs, at the start of the native group of its first consumer, so that it does not split the group. The groups are predicted before culling. Without a consumer in the recorded sequence it follows its inputs and is culled like any other pass.

An input written inside or after that group throws, and so does a cycle among declared passes. What a declared pass reads must therefore be written before the whole group of its consumer, not just before the consumer.

### Native groups and segments

Adjacent raster passes merge into one native render pass. Passes of one queue merge into one submission segment, which is queued as a unit.

| Between two passes | New native group | New segment |
|---|---|---|
| the queue changes, or the later one waits on a fence of the other queue | yes | yes |
| the earlier one signals a fence the other queue waits on | no | yes, after its group |
| the later one creates a resource with the physical descriptor of one released in the open segment | no | yes, before its group |
| a pass outside native render passes stands between them, or one of them is outside | yes | no |
| the size or sample count differs, there is a second depth texture, or the attachments would exceed eight with depth | yes | no |
| the later one samples an attachment of the group, or attaches a texture an earlier pass of the group samples (except when it attaches, read-only, the depth the group already holds) | yes | no |

- Creates and constant uploads of a group move before it, fences and releases after it, because none of them may run inside a native render pass.
- Unity exposes no GPU heap, so memory is reused only when `ResourcePool` hands a released allocation to the next create of the same descriptor. A released allocation reaches the pool only once its segment is queued, so a create in the same segment would allocate a second one; the third row ends the segment to let it reuse the first.
- Sampling the depth it is tested against ends the group that wrote it, so the depth is stored before the pass starts a new one: `RasterDBuffer`, `RasterCameraMotion` and `RasterDeferredShading` rely on it. `RasterForward` attaches the sideband that `RasterDeferredShading` samples, so a frame with a sideband shades them in two groups.
- The store of a graph-owned texture that no later pass uses is dropped, and on Metal such an attachment can become memoryless. Only an imported texture keeps its content past the graph.
- `SetInputAttachment` reads a color attachment of the open group without ending it. When the pass also samples one of its inputs, or is outside native render passes, the graph binds all of them as ordinary textures instead. `InputAttachment.hlsl` hides which one runs. Depth is not allowed. The builder assumes that the device supports input attachments and does not ask it. Only tests use them today.

These passes run outside native render passes:

| Pass | Reason |
|---|---|
| any pass that binds a mip or slice other than 0, such as the decal map copies | a native group binds whole targets |
| gizmos | Unity forbids them inside `BeginRenderPass` |
| UI overlay | Unity does not expose the overlay list for a native render pass |
| the pass that writes the camera target (`RasterFinalOutput`) | the backbuffer has no `RenderTexture` to take the attachment format from |
| direct decals, the Editor display depth (`RasterEditorDisplayDepth`) | they call `EnableNativeRenderPass(false)`; the code gives no reason |

### Contracts

- A designed path is not disabled to quiet the Console: no `EnableAsyncCompute(false)` as a correctness switch, no `throw` replaced by `return false`, no dispatch of count 0 that only looks wired. An unimplemented feature is not recorded.
- An invalid `RGTextureHandle` or `RGBufferHandle`, a failed query or a failed resolve fails at record or setup. `Texture2D.blackTexture`, a lighting buffer used as history and an empty `RenderTargetIdentifier` are never bound. Unity's "temporary render texture" message means an empty identifier, not a `GetTemporaryRT` call: check handle validity, pass order and which producer must register the ID.
- Graph textures are created, imported or taken from `ResourcePool`; hot paths do not call `GetTemporaryRT`. Mip chains stay in one compute pass: the graph tracks resources, not subresources.
- Every buffer in the pool, the graph and the caches is a `GraphicsBuffer`; `BufferDescriptor.target` is its `GraphicsBuffer.Target` (default `Structured`; indirect arguments declare `IndirectArguments | Structured`). An external `GraphicsBuffer` import builds its descriptor from the buffer's count, stride and target and lands in the same `RGBuffer.resource` as a pooled one.
- The scoper belongs to the graph builder and clears with the recorded graph. A key names one producer's output for the whole graph: a producer registers only its own fixed key, and nothing moves or republishes a key (R18).
- A stage whose producer depends on features is read through `ViewContext.sceneColor`, derived with the same conditions those producers record under; consumers do not guess among `LightingBuffer`, `FoggedSceneColorBuffer` and `TemporalOutputBuffer`.
- With a linear intermediate, the debug view keeps its input under `PreDebugColorBuffer`, writes `DebugViewBuffer`, and `DisplayColorBuffer` is registered once from `sceneColor.display` as the present source.
- Feature code uses `IComputeCommands`, `IRasterCommands`, `IRaytracingCommands` and `ITransferCommands`, implemented by graph encoders. Each encoder keeps its pass type's restrictions and forwards to one `RGCommandCore` that holds the command buffer and the graph's own `RGResourceFactory`; there is no global current factory and no wrapper outside the graph. Graph handles are bound only through an encoder, which resolves them through that factory, so a handle kept from an earlier graph is rejected where it is bound.
- While a pass executes in an Editor or checks build, the factory knows that pass and every graph handle an encoder binds must be declared by it: a texture sampled (`ReadTexture` or `WriteTexture`) or pass-local, a buffer or constants read, written or pass-local. An attachment alone declares no shader read; the failure names the pass and the resource and comes before the lifetime check. Raw `GraphicsBuffer` and `RenderTargetIdentifier` bindings, mesh submission, input-attachment binding and pass-constant uploads are outside this check.
- `RGTextureHandle` and `RGBufferHandle` have no implicit conversion to a Unity resource, and encoders define no `implicit operator CommandBuffer`.
- Encoders take shader property IDs, never names, and no `params` overloads; the unified ray-tracing acceleration structure, `SetRayTracingShaderPass` and `DispatchRays` keep a name because Unity has no ID variant.
- A compute keyword is set through `SetKeyword(ComputeShader, in LocalKeyword, bool)` on the encoder, not on the shader.
- Except in the mesh, transform-version and capture passes, a compute pass's per-graph constants are one GPU-RECORD written at record time with `WriteConstants`, which returns an `RGConstantsHandle`: the record is staged in 16-byte units and copied, when the pass begins and on that pass's queue, into a pass-local pooled constant buffer, which the encoder binds with `SetComputeConstantBufferParam`. The buffer is an ordinary pass-local graph resource, so its lifetime and queue fences are the graph's.
- A record mirrors its HLSL `cbuffer CBV_<Name>` field for field at the cbuffer packing offsets and fills whole 16-byte registers; the `records` static check compares the offsets.
- Only values that differ between dispatches of one pass execution are set per dispatch, as loose globals (`RenderGraphConstantsGpuTests` covers the record path).
- The read-only flag of the depth or the stencil plane is set only when the pass declares that plane read-only through `EDepthAccess` and does not write it.
- A raster pass that attaches depth read-only may sample that depth through the same handle only after declaring it with `ReadTexture`; the declaration keeps the pass out of a native group that writes that depth, so the store precedes the sample.
- A compute pass binds the stencil plane with `SetComputeTextureParam(..., RenderTextureSubElement.Stencil)` and decodes the loaded value with Core RP's `GetStencilValue` (§8).
- The camera depth-stencil format is `D24_UNorm_S8_UInt` or `D32_SFloat_S8_UInt` (`EDepthStencilFormat`); shadow atlases keep their own depth formats.
- A full-screen raster pass draws one procedural triangle: `DrawProcedural(identity, material, pass, Triangles, 3)` with the vertex position from `SV_VertexID` (`Shaders/Library/FullScreenTriangle.hlsl`). `IRasterCommands` has no mesh draw and the package has no full-screen mesh.
- A color-only target uses the color-only `SetRenderTarget` overload; an empty depth identifier is never put in a `RenderTargetBinding`.
- Attachment Load is a read. Depth that a later effect or capture consumes is stored.
- A pass is named by its `ProfilingSampler`. `ProfilingSampler.Get` returns null in non-development players, which have no profiler: such a pass records and executes the same without a name, and a null sampler opens and closes no profiling scope.
- `CommandBufferPool.Get()` is unnamed. Camera and pass groups use `ProfilingScope(cmd, sampler)`. A `ProfilingSampler` name never matches a `cmd.BeginSample(string)` argument.
- In-pass markers use a cached `ProfilingSampler` of that name (`BloomDownsample`, `BloomUpsample`, `MeshViewOcclusion`, `WriteDrawList`). `ProfilingScope(sampler)` without a command buffer is a CPU-only track.
- CPU time has four owners and does not reuse a pass `ProfilingSampler`.
- The pass sampler, including `CustomSamplerId`, is the GPU and execute name.
- The pipeline owns `Record.<method>` around each call inside `RecordCamera` and around the base's required-producer check, and `ProcessLight.<stage>` around shadow-cache configuration, cookie resolution, probe resolution, content features and the camera command execution.
- Lighting owns `Light.<stage>` and `Shadow.<stage>`. Mesh owns `UpdateMeshWorldGPU` and `Mesh.<stage>`. The render graph owns `RG.Compile.<stage>` and `RG.Execute.<stage>`, and those names do not mention a pipeline or a mesh.
- Each table is `static readonly ProfilerMarker` fields on that layer. `Begin` and `End` do no work in a non-development player, and none of these markers is written into a command buffer.
- RAW, WAR and WAW hazards compile on the effective queue, gated by device async-compute and fence support. An async-queue fence is never queried as a CPU completion signal on a Metal device that does not support it.
- Native submit, queueing the final fence and accepting the frame transaction are three results. A fence that was never queued acknowledges no work.

## 6. Resources and history

### Pool

`ResourcePool` owns the physical textures and buffers of the graph and of its other clients; nothing else in `GPUResource` or `RenderGraph` allocates GPU memory. A handle carries the lease of its acquisition, and returning a resource through a handle of an earlier acquisition throws. Returning a resource says that its owner is done, not that the GPU is; the pool keeps its recorded and queued uses and decides by the next use:

| Next use | Allowed |
|---|---|
| the same GPU queue | at once; queue order separates the uses |
| the other GPU queue | behind a queued wait on the earlier use |
| CPU `SetData` | with no recorded or queued use left and a CPU-queryable completion passed; otherwise the caller needs another allocation. A new CPU frame is not such a completion |

After each successful submission the pool evicts what has been idle for more than two submissions, oldest first, while it holds more than its retention watermark, and destroys it once its fence passes. The CPU never waits. The watermark bounds what the pool keeps, not what a frame may use. The byte counters are format estimates, not driver residency.

### History

`HistoryCache` is the only store of image history. It borrows a committed and a pending target per ID from the pool, and its owner disposes it before the pool.

- `HistoryCache.Read(id, descriptor, resetHistory)` is the one validity rule: same logical layout, committed at least once, not discarded by the camera's reset. An effect that can skip frames also checks that the last accepted frame produced it (`ScreenSpaceCameraState`).
- A producer writes the pending target directly. Pending and committed swap, descriptors included, only after the camera executed and the frame was submitted. A failed camera or frame resets that camera's history.
- Reading never replaces a committed texture, so a failed resize keeps it.

Mesh transforms are the exception, because every camera shares them: `MeshWorldGPU.transformVersions` holds immutable matrix and generation buffers per entity slot, and a camera keeps a reference to the version its last accepted frame drew. A previous transform counts only when the world, the slot range and the slot generation still match.

### Frame transactions

GPU state written ahead of acceptance belongs to an `IFrameTransaction`. `Render` drives all of them in one order: `BeginFrame`; `GraphFailed` for a camera graph or frame-scope graph that threw; `CommitFrame` or `RollbackPending` by the frame's submission; `FlushRetired` with the fence behind which replaced resources return to the pool. Pipeline-wide owners are listed once on `RenderContext`, camera-owned ones on `CameraFrameState`, whose feature state registers through `CameraExtensionKey<T>` as an `ICameraStateExtension`.

| Owner | When a graph fails |
|---|---|
| a camera's history, atmosphere view cache, combine LUT and feature state | discards all of that camera's pending writes |
| shared atmosphere cache, shading lookup tables | drop pending targets that no queued pass produced; what another camera produced stays |
| cookie atlas, probe atlas, decal texture arrays: written in place | return the unproduced reservations. After a queue failure an accepted copy may still write, so they stay pending until completion invalidates them |
| local shadow cache: written in place | nothing; commit invalidates every tile recorded but not queued |
| scene wind | nothing; a frame's wind becomes the previous wind only when the frame commits |
| global illumination | abandons the staged frame, so no page, run or version commits without its upload. A camera that fails later in the call abandons it too: the records are written again next frame, and only that frame's progress is lost |

The mesh transform versions and the ray tracing environment complete with the frame outside this interface.

### Logical size and capacity

A texture has two sizes. Its logical size is the pixel coordinates and the dispatch bounds; its allocation is what the pool matches. A camera keeps a `TextureCapacityState` each for internal and display extents: capacity grows ahead of the requested size and shrinks late, so resizing a view rarely reallocates, and a change of capacity alone keeps history valid. Lookup tables, atlases and external targets are allocated exactly.

Shaders see both. Binding a graph texture to a property in the generated view registry also writes its logical size and capacity, scaled for a mip binding, to the property's `_InfinityView` companion; normalized sampling goes through `TextureView.hlsl`, integer loads use logical pixels, and material textures are unaffected. A graph texture without a logical size is rejected there, and so is a texture from outside the graph unless the caller states its view with `TextureView.Whole` or an explicit `TextureView`.

A `RenderTextureDescriptor` is not a stand-in for `TextureDescriptor`: the conversion drops the depth-stencil format and the mip count.

### Depth values

A clear depth and a sampled depth are different values. Clears take `GraphicsConventions.ClearDepthFar`, where 1 is always the far plane; Unity flips it for reversed Z. A comparison against a sampled depth uses `GraphicsConventions.SampledFarDepth`, which follows reversed Z.

### Contracts

- Image history lives only in `HistoryCache`. A same-frame scoper ID that has not been written is not history. Shared-cache validity comes from queue-accepted production, independent of camera success.
- `ReleaseBuffer` and `ReleaseTexture` keep recording references and queued use. Cancelled recordings release only their recording references. Partially queued or uncertain submissions stay protected. Pool return is not proof of safe CPU reuse.
- Camera framebuffer descriptors declare Internal or Display sizing.
- Screen-binding registries are generated only by `python3 -B Tools/TextureViews.py --write`, never by loading assets; the offline gate checks them.

## 7. Mesh drawing pipeline

`MeshComponent` content is not submitted through a renderer list. The pipeline owns its scene tables, culling and draws, in five layers from stable to per request. Authoring is in the Manual ([Mesh content](Docs~/Manual/mesh.md)).

| Layer | Holds | Lives | Folder under `Runtime/Mesh` |
|---|---|---|---|
| World | entities, shared element sets, sections, materials, poses, cell grids and their GPU columns | with the pipeline | `World`; the grid in `View` |
| Pass | per entry of the pipeline's pass table, the cached draw command of every set element that pass draws | with the world | `Pass` |
| View | what a list culls against, the counterpart of `CullingResults` (R11): each entity's visibility and level of detail | one graph | `View`, `Graph` |
| Draw list | one view and one pass: the occupied draws and their instances. The two backends belong to the world | one graph | `DrawList`, `Backend` |
| Graph | the builder's extension: declares the producer of each nonempty list, prepares only lists that have a consumer, and releases views and lists with the graph | with the builder | `Graph` |

```text
entity -> element set -> set element -(pass cache)-> command: section, material, state key
cell grid -> culling job -> visibility and level per entity -> list build -> occupied draws -> procedural (CPU) or indirect (GPU)
```

Index spaces are entity, element set, set element, command, draw and instance; arrays are named `<from>To<to>`. An entity's index is also its transform slot on the CPU and the GPU.

### World

Structure and poses change on different paths. Structure (which entities exist, their flags, masks, element sets and material state) changes in one `MeshWorldUpdate` transaction. Every pass cache prepares before anything is published; a failure up to then leaves the transaction open and `Dispose` rolls it back. Publication itself cannot be rolled back. An entity takes its initial pose at creation; later poses are written outside transactions and have no undo. One case crosses over: registering a dynamic entity, or changing its `MeshEntityBounds`, recomputes its world box when the transaction publishes.

Readers do not subscribe to changes; they compare revisions:

| Revision | Advances when | Readers |
|---|---|---|
| `staticGridRevision` | a static entity is created, removed or re-posed; its `Visible`, `CastShadow` or `AffectIndirect` flag or a mask changes; it gains its first or loses its last element set | cell grid, `ShadowCasterBounds`, global illumination |
| `dynamicGridRevision` | the same facts of a dynamic entity, and a change of its `MeshEntityBounds` | cell grid, `ShadowCasterBounds`, global illumination |
| `transformRevision` | any pose or world box changes; an entity is created or removed. Never without a transform-dirty slot, so a change of mobility alone does not advance it | transform versions (§6), ray tracing |
| `structuralRevision` | an entity is created or removed; its flags, masks, element set or mobility change; a material's state changes | ray tracing, global illumination |

- A change of mobility advances both grid revisions and `structuralRevision`: a static and a dynamic entity differ in their ray tracing mask and record. Dynamic motion never advances the static one, so the static cells and the static half of every caster query survive it.
- The grid build and the culling jobs read the entity tables on workers. Whoever writes those tables calls `MeshEntityGrid.Complete` first. Culling depends on the build as a job; during recording only `ShadowCasterBounds` waits for it on the main thread.

### Pass

The pass table is pipeline data (R1): `PipelineCapabilities.meshPasses` reaches the world at construction, and a `MeshPassId` is an index into it. The mesh code never names a pass; the desktop table is `InfinityMeshPasses`. Lighting learns which entry holds the casters from `PipelineCapabilities.shadowCasterPass`. Each entry has its own profiling token; entries with different filters may share a shader LightMode.

An entity is in a pass when it has the flags the pass requires and its element set has an element that pass draws. That is evaluated from the entity and the set, and no per-entity result is stored, so spawning an entity whose set the pass already draws changes no command and uploads no pass table.

### Frame

| Step | What it settles |
|---|---|
| Proxy update, once per `Render` | One transaction for all queued component edits, then static poses, then dynamic poses, then the grid build, which is scheduled and not awaited |
| `UpdateResidency` | GPU columns and the next transform version. Recorded work keeps the version it was recorded with |
| Record | Passes cull views and create lists. A new list rents its buffers from the pass's worst case and freezes the pass cache's revision; a cache that changes before execution makes the list throw |
| Compile | A list without a live consumer is released and produces nothing. Each batch that a live list reads is culled once, then each list is built from it, all on workers |
| Execute | Producers complete the jobs, upload and dispatch. Raster consumers only submit draws |
| Release | Buffers return to `ResourcePool` behind the submission's fence |

Adjacent views of one `CullMeshViews` call that share a level-of-detail projection form a batch of up to 32. An occluded view refines a batch result against a Hi-Z pyramid; a remainder view is derived from two occluded views and culls nothing. The camera's use of them is in §4.

### LOD

The levels follow `LODGroup` semantics, described in the Manual. Two encodings are shared between C# and HLSL and change on both sides together:

- The visibility word of an entity is `0` when culled, otherwise `1 | level << 8 | fade << 16`: a cross-fade scaled by `65534`, or `65535` for none. `MeshLODSelection` writes it; the CPU list builds and `Compute_MeshDrawPipeline.compute` read it, and the shader repeats both constants.
- A dithering pass draws the outgoing level with factor `+f` and the incoming one with `-f`, so `LODDitheringTransition` keeps complementary pixels. Fading instances follow the stable ones, with their factors packed from `InstanceFadeBase`; `Shaders/Library/GPUScene.hlsl` reads them for passes compiled with `INFINITY_LOD_DITHER`.

### Content

`MeshComponent` draws a `MeshAsset`; edits reach the world only through the proxy update. A drawn material that displaces vertices puts its entity in the motion pass whatever the component's motion setting and widens its bounds (§8 Wind).

### Backends and shaders

The base resolves the requested policy once per camera: a diagnostics override wins, then the Rendering Debugger, then the pipeline asset. `MeshWorld.SelectBackend` turns it into a backend per pass and device. Translucent color always records on the CPU, because the GPU's atomic append keeps no order. The choice changes cost, not the image (P6). A shader takes part by declaring `InfinityMeshInstancing = True` (§8).

```csharp
Span<MeshViewDesc> views = stackalloc MeshViewDesc[1];
views[0] = new MeshViewDesc(cullingContext, motion);
Span<RGMeshViewHandle> viewHandles = stackalloc RGMeshViewHandle[1];
graph.CullMeshViews(views, viewHandles);
RGMeshDrawListHandle drawsHandle = graph.CreateMeshDrawList(viewHandles[0], m_GBufferMeshPass);
passData.meshDrawListHandle = passHandle.UseMeshDrawList(drawsHandle);
// execute:
cmdEncoder.SubmitMeshDrawList(passData.meshDrawListHandle);
```

### Contracts

- Structural edits use atomic `MeshWorldUpdate` transactions (`SetEntityElementSet`, `SetMaterialState`, `SetEntityDesc`, `SetEntityMobility`, `SetEntityPriority`); shared `MeshElementSet` records keep deduplicated sorted sub-elements immutable while referenced.
- CPU `MeshCellCullingJob` + `MeshEntityGrid` is the sole frustum, mask and LOD authority for both backends; GPU compute refines occluded views (`MeshViewOcclusion` / `MeshViewOcclusionHistory`) and compacts draw lists (`WriteDrawList` / `WriteDrawListRemainder`) without diverging on LOD thresholds or bounds.
- Both State-key builders pre-size and pre-allocate occupied draws only from deduplicated pass totals and count/prefix-sum passes: non-occluded views submit 0 empty indirect draws, and non-fading passes allocate 0-byte fade buffers.
- `TranslucentColor` passes always sort by entity priority, then back to front, on the CPU backend; ray tracing reads LOD 0 sections independently of per-view LOD culling.
- `static_check` enforces that draw-list build code never evaluates culling or LOD selection (`meshvisibility`), `MeshViewRegistry` owns CPU culling scheduling, shadow views are batch-culled with `CullMeshViews` and construct no occluder (`meshpasses`), and `SubmitMeshDrawList` issues draws only (`meshsubmit`).
- Mesh producer markers are `UploadMeshView`, `ComputeMeshView` (in-pass `MeshViewOcclusion`), `ComputeMeshDrawList` (pass token + `WriteDrawList`) and `UploadMeshData`; draw markers are `Shadows.DrawMeshDirect` / `Shadows.DrawMeshIndirect` and `RenderLoop.DrawMeshDirect` / `RenderLoop.DrawMeshIndirect`.

## 8. Materials and the opaque color path

### Surface shaders

A surface shader is a composition: an `.infinityshader` picks one geometry, one surface and, when it is lit, one shading component, with features, passes and parameters, from the libraries in `Shaders/Composition/`. An engine-free compiler (`Editor/ShaderComposition/Core/`) writes its ShaderLab and the schema the inspector reads. The language, the functions each component defines and the snapshots are in the Manual ([Shader authoring](Docs~/Manual/shader-authoring.md)).

| Shader | Shading model | Routes and stages | `MeshComponent` draws it |
|---|---|---|---|
| `InfinityPipeline/Surface` | Surface | Deferred, Forward, T0–T2 | yes |
| `InfinityPipeline/LayeredSurface` | Surface | Deferred, Forward | yes |
| `InfinityPipeline/Hair` | Fiber | Forward | yes |
| `InfinityPipeline/Unlit` | none | `SRPDefaultUnlit` and T2, no routing | no |
| `InfinityPipeline/TerrainLit`, with its base, add and basemap shaders | Surface | Deferred | no, Unity draws terrain |
| Shader Graph Lit | Surface | Deferred, Forward, T0–T2 | yes |

`InfinityPipeline/Decal` and `InfinityPipeline/RasterReflection` (§9) are hand-written ShaderLab.

- The importer adds the shader under the identifier `MainAsset`. The local file ID that follows from it is what every material of a composed shader stores, so the identifier never changes.
- A keyword the material owns is `shader_feature_local`, one Unity sets on the material is `multi_compile_local`, and a pipeline capability is a global `multi_compile` on the pass.
- Material maps share samplers (`sampler(_BaseMap)`, one per layer of LayeredSurface), to stay within the 16 of a stage.

`Shaders/Library` is layered, and includes point down:

| Layer | Files | Knows |
|---|---|---|
| Pass | `Pass/` | The shading cores (`*Shading.hlsl`, `SurfaceDecals.hlsl`), shared by compositions and Shader Graph, and the composed pass entries (`*Pass.hlsl`), which Shader Graph does not use |
| Integration | `Lighting/LightIntegration` | The direct-light loop; it names no material |
| Shading model | `Shading/SurfaceShading`, `FiberShading` | How a surface reflects one light and the environment. One per program, called through fixed names |
| Components | `Geometry/`, the `*Surface` files of `Material/` | Vertex inputs and wind; the surface a material evaluates |
| Material | `Material/SurfaceData`, `SurfaceBlend`, `DecalLook` | What a surface is, and the one way layers, terrain and decals mix |
| Foundation | `BSDF/`, the rest of `Lighting/` and `Shading/` | Lobes, light samples, visibility, baked light and sky, screen-space signals, look-up tables |

`ShadingLookupPass` registers three products for every camera before the first lit pass: the DFG table, the diffusion profile buffer and the pre-integrated skin table. `ShadingLookupTables` owns them as a frame transaction and rebuilds the last two when the asset's profiles change.

### Routing

A material's route and stage are two serialized properties, `_SurfaceRoute` (0 Deferred, 1 Forward) and `_TranslucentStage` (0 opaque, 1 T0, 2 T1, 3 T2). What its shader allows is in subshader tags, so C# needs no list of shaders:

| Tag | Comes from | Used for |
|---|---|---|
| `InfinityRoutes` | the shading component | the routes a material may take; a shader without it cannot be routed |
| `InfinityForwardKeywords` | features marked `forward` | an enabled one forces Forward |
| `InfinitySubsurfaceKeyword` | the shading component | screen-space scattering: stencil bit 2, opaque only |
| `InfinityVertexDisplacement`, `_KEYWORD:_BoundProperty` | features with a `displacement` | motion vectors every frame, and the culling margin (Wind below) |
| `InfinityTextureKeywords`, `_Texture:_KEYWORD` | features marked `auto`; written by hand in Decal | `MaterialKeywordUtility` turns the keyword on while the map is assigned |
| `InfinityMeshInstancing` | `meshinstancing` | whether a `MeshComponent` may draw the shader |

The compiler writes them; a Shader Graph Lit target writes the first and the last. `MaterialRouteUtility.RouteEnablesPass` maps route and stage to passes for both consumers: the pass enables on the material, which renderer lists read, and the pass caches of the mesh pipeline.

`ApplyPassState` writes the state derived from the two properties, the routing tags and the emission color: the route a keyword forces, pass enables, the GBuffer stencil reference `_StencilRefGBuffer`, the render queue, `RenderType` and `AlwaysRenderMotionVectors`. It validates all of it before the first write. `routingChanged` tells mesh components to read a material again. A material that no longer reads loses its cached route and is refused; the last valid route is not kept.

### Opaque color path

What a later pass can compute again from the GBuffer, depth, lights and probes is not stored. What it cannot, the geometry draw writes once. Deferred and forward share one geometry draw and one representation.

| Target | Format | Written by | Content |
|---|---|---|---|
| GBuffer A | `R8G8B8A8_SRGB` | `RasterGBuffer`, direct decals (§9) | albedo, roughness |
| GBuffer B | `R8G8B8A8_UNorm` | `RasterGBuffer`, direct decals (§9) | octahedral normal 8+8, metallic, specular level |
| Scene Color (`LightingBuffer`) | `B10G11R11_UFloatPack32` | the passes below, in order | lit color |
| Sideband | `R8G8B8A8_UNorm`, allocated only for a reader | `RasterGBuffer`; R by `RasterForward` | R diffuse share of a forward pixel, 0 on a deferred one; G and B baked visibility of the two mixed directional lights; A light channels (high nibble) and subsurface profile 1..15 (low nibble, 0 = none) |
| Depth-stencil | `D24S8` or `D32FS8` | depth prepass, terrain included; stencil below | depth, pass admission |
| Motion | `R16G16_SFloat` | `RasterMotion` | velocity; no previous depth |

| Stencil bit | Written by | Tested by |
|---|---|---|
| 0 object motion | the object motion draw | camera motion, `NotEqual` |
| 1 deferred | `RasterGBuffer`, `WriteMask 6`: `Ref 2` | deferred shading and emission |
| 2 subsurface | the same draw: `Ref 4`; plain Forward writes `Ref 0` | screen-space scattering |
| 3–7 | user passes; the depth prepass clears all eight bits | user passes |

The stencil admits passes and holds no lighting, visibility or channel state. `Stencil.hlsl` and `StencilBits` hold the same constants. Every pipeline stencil block states both masks inside `0x07`, because Unity's default is 255 (`stencilmask`).

Scene Color is built in this order:

| Pass | Pixels | Scene Color becomes |
|---|---|---|
| `RasterGBuffer` | every lit opaque surface, on the prepass depth | indirect diffuse: `GeometryDiffuseColor` · `EnvironmentIrradiance` · material occlusion |
| `RasterDeferredShading` | bit 1 | `rgb + color · a`: direct light, environment specular and SSGI are added; `a` keeps the indirect diffuse that occlusion and SSGI leave |
| `RasterEmissive` | bit 1, where the material enables the pass | emission added |
| `RasterForward` | forward materials, `ZTest Equal` | replaced by the complete shading, emission included; the diffuse share goes to sideband R |
| `RasterSubsurfaceScattering` | bit 2 | the diffuse share blurred (§11) |

- Deferred shading rebuilds the Surface model from the GBuffer (`SurfaceFromProxy`) and reaches the stored indirect term only as its blend destination. The blend gives what `ComposeIndirectDiffuse` gives in forward; the two change together.
- `EnvironmentIrradiance` is what `FetchBakedLighting` found, a lightmap, probes or the global illumination field (§17), else the sky.
- Material occlusion scales indirect diffuse only, in both routes. It is not stored, so specular occlusion comes from the screen signal.
- The `DeferredLighting` capture sits between deferred shading and emission, so its image has no deferred emission.
- `SurfaceLightingInputs` declares and binds the lighting inputs of the deferred, forward and translucent passes. `GBufferPass` binds its own: what `RasterGBuffer` needs for the baked and sky irradiance. A translucent surface reads no signal of the opaque depth: ambient occlusion, SSGI, SSR, contact shadows or raster reflection.
- `ViewContext.sideband` alone decides whether the sideband exists: with rendering layers, a recorded mixed light, or recorded subsurface scattering. Without it readers take the defaults of `Sideband.hlsl`: full visibility, all channels, no profile, no diffuse share.

Not stored by design: a separate baked diffuse or 4-channel shadowmask target, surface route or flag bits, per-pixel subsurface thickness, material occlusion, indirect diffuse or specular targets, an SSR/SSGI composite target.

**Native terrain.** Unity submits terrain through the camera's renderer lists, outside the mesh pass table. It takes the deferred route only and draws its depth, holes included, in the prepass, so its GBuffer pass tests `ZTest Equal` like any other surface.

### Wind

`WindModule` builds one wind per frame for all cameras, so shadows shared between cameras do not depend on one of them. The previous wind is the one the last submitted frame used, kept by the frame transaction: motion vectors see the deformation that was drawn. `WindUniform` carries both and is uploaded once per render call, before the cameras.

- Every pass that rasterizes a `_WIND` mesh in the world, all but `Meta`, bends it with the same function and the same inputs, evaluated `precise`: the passes that test the prepass depth with `ZTest Equal` depend on it. The passes that write motion (the motion pass and T0–T2) evaluate it a second time, with the previous wind and transform.
- The displacement bound joins the shader and culling. The shader clamps to the material's bound property, and a `MeshComponent` takes the largest bound of its materials, as of the last routing notification, as the world margin of its `MeshEntityBounds`, which widens every world box at any scale. The bound must be finite and not negative; reading it raises otherwise. A `MeshRenderer` keeps its mesh bounds.

### Contracts

- The octahedral world normal has one encoding, `Shaders/Library/GBufferNormal.hlsl`, which depends on no other library: GBuffer B and GTAO/RTAO use it.
- `MaterialRouteUtility` is the only route and stage parser; there is no second parser or rounding path. Exact values are validated before derived mutations. Runtime edits of `_SurfaceRoute`, `_TranslucentStage` or a routing keyword call `ApplyPassState`. An inspector redraw does not apply derived pass state or mark every referencing `MeshComponent` dirty.
- A lit program includes exactly one shading model, before `SurfaceData` and `LightIntegration`; the light loop and the pass cores call only the model's fixed functions. The environment BRDF has one authority, the DFG table; no shader evaluates an analytic environment BRDF approximation.
- The material schema, the generated `UnityPerMaterial` layout and the snapshots come from one compiler revision; a compiler change bumps `ShaderCompositionCompiler.Version` and regenerates the snapshots. Editor load and reimport compile in memory and never write a source asset.
- Metal value and out helpers initialize their results before guarded work and return once where the cross-compiler requires a single exit.
- Resource access stays behind its validity gate. A rejected surface keeps its raw depth.
- Ray loops exit through an explicit found state and `break` without changing traversal order. Diagnostics are not suppressed and a callee result is not replaced with a caller-side default. Kernel bounds exits and group-barrier participation keep their meaning.
- A degenerate normalization is guarded before a reciprocal length; two are not: the half vector of `InitBSDFContext`, which relies on `saturate` after it, and `AnisotropicReflectionNormal`, whose input vanishes only for a fully anisotropic lobe seen exactly along its grain.
- Required resources are bound and physical inputs validated at setup; no fallback texture substitutes.
- Compute passes take kernel index and thread-group size from a `ComputeKernel` resolved once and derive dispatch group counts from that size; STP, FSR, the transform-version copy and the SSR and SSGI tile passes state their group size in C#.
- Deferred shading is a three-vertex raster draw. The clustered light lookup keeps 16×16 tiles.
- Shader warning acceptance is public `ShaderUtil` diagnostics after a production dispatch or draw, a fresh log window and the current Example feature chain. A fixture, a reimport or `FindKernel` alone is not that acceptance.

## 9. Lights

Lights, reflection probes and decals follow one pattern: a module of the scene world (§2) holds the table and the atlas, and a context (`LightContext`, `ReflectionContext`, `DecalContext`) is rebuilt for each camera from what it sees. Authoring is in the Manual ([Lights](Docs~/Manual/lights.md), [Decals](Docs~/Manual/decals.md), [Reflection probes](Docs~/Manual/reflection-probes.md)).

### Light shape

`InfinityAdditionalLightData` is the light. A native `Light` without it is not rendered in raster, ray tracing or global illumination, and is counted in the Rendering Debugger. The native `Light` mirrors the component, so that Unity's culling, the lightmapper and the gizmos match the renderer.

- `ApplyToNative` is the only writer of the mirror. Setters, `Reset`, animation, the Inspector and `OnValidate` call it; loading never does. The renderer does not see a direct write to a mirrored native field. Adding the component adopts the native values (`Reset`), so the image does not change.
- `intensity` is stored in the canonical unit of the light's shape: Lux for directional and box lights, Nits for rectangles and disks (a disk cone included), Candela for the rest. `LightIntensityUtility` converts at the edges, in the inspector and the IES importer; record packing and the lightmapper read the stored value. `ResolveRadiance` is linear color times temperature tint times intensity.
- `LightRecord` has no shape enum. A shape is the combination of its parameters and `LightRecordFlags`, which mirror the `LIGHT_FLAG_*` defines of `LightRecord.hlsl`.

### World light set

`LightModule` packs one `LightRecord` per light with a valid shape once per frame, before any graph (`LightRecordPack.PackWorld`), off-screen lights included. A record is packed again when the table or `InfinityAdditionalLightData.s_Revision` changes, and posed every frame. It holds no per-view field: no distance fade, no shadow, cookie or baked-visibility slot. Global illumination reads this set.

`LightContext.Build` copies the records of the camera's visible lights and patches those fields (`ApplyView`). It resolves the radiance again, so a `beginCameraRendering` callback can switch on or recolor a light for one camera; the pose stays the frame's.

### Light list

`LightContext.Build` sorts the visible local lights by view depth and writes logarithmic depth bins on the CPU; `ComputeLightTileMask` writes the screen-tile masks on the GPU. `LightLoop.hlsl` intersects the two for every reader: deferred, forward and translucent shading, contact shadows, volumetric fog and clouds, and the lighting debug view. The tiles are not culled by opaque depth, because translucent surfaces and volumes read the same list.

### Reflection

Two paths fill the specular environment. They share `ReflectionProbeRecord`, whose influence and projection only `ReflectionRecordPack` builds and `ReflectionProjection.hlsl` evaluates, and the prefiltered probe atlas, so influence, fade, projection and roughness mapping agree.

| | Clustered probes | Raster reflection volumes |
|---|---|---|
| Source | Unity `ReflectionProbe`, and relit global illumination captures below them (§17) | `InfinityRasterReflectionVolume`: its own mesh, cube and material |
| Limit | the atlas slots: probes around the camera first, then by importance, then the nearest | the atlas slots |
| Order | importance, then the smaller volume; blended front to back | `drawOrder`; drawn over each other |
| Evaluated | in the shading pass, through a `SpatialClusterIndex` | `RasterReflectionPass`, before deferred shading, into a premultiplied `R16G16B16A16_SFloat` target |
| Read by | deferred, forward and translucent shading, the lighting debug view | deferred and forward only, over the probes and the sky |
| Atlas slot | reused least recently used | pinned while the volume holds its cube |

- `ProbeModule` updates every volume again for every camera, because a failed camera returns its atlas reservations. It is the only writer of the volume renderer's property block. A volume without a slot gets a record without a slice, which the shader skips.
- Unity culls a `ReflectionProbe` by its box, so a sphere influence larger than the box can vanish while still visible. Probe rendering layers are not supported.

### Decals

A decal's look is its material. All three paths evaluate `InfinityPipeline/Decal` to the same `DecalLook` (`DecalLook.hlsl`): the color, the normal and one weight per attribute. A Shader Graph decal writes its outputs with its alpha as the only weight.

| | DBuffer | Clustered | GBuffer target |
|---|---|---|---|
| Runs | its own pass, between the depth prepass and the GBuffer | inside the GBuffer and forward surface shaders, over the DBuffer | its own passes after the GBuffer |
| Chosen by | `_DecalTarget`, when not clustered | the component's `Execution Mode` | `_DecalTarget`, when not clustered |
| Material read by | the drawn pass | `DecalContext`, once per camera, into a record; maps are copied to `DecalTextureArray` | the drawn passes |
| Changes | every attribute, by weight | every attribute, by weight | base color and metallic by weight; with Replace Normal, what it affects is replaced where it covers at least half |
| Forward shading and baked or sky irradiance | follow the decal, on a model that receives decals (Hair does not) | as DBuffer | keep the surface beneath |
| Light channels | ignored | respected | ignored |
| Shader Graph decal | yes | no | yes |

- Within a path, decals apply in ascending `drawOrder`. The GBuffer target blends all its decals before any of them replaces, so a replace wins over a blend whatever their order.
- The GBuffer target cannot blend roughness and specular level: both live in alpha, which carries the blend weight.

### Atlas contents

The cookie atlas (cookies and IES profiles), the probe atlas and the decal arrays are written in place and outlive the frame. They share one content transaction (`AtlasContent`, `AtlasUploadQueue`) and keep their own allocation.

- A copy is pending until its pass is queued, and its content is valid once the frame commits. From the moment it is queued the old content is gone, so a frame that then fails leaves the region invalid, not old.
- A camera that fails before its copy is queued returns the reservation, and the next camera of the frame copies the same content.
- A region used this frame is never reclaimed in the same frame. A probe, volume or clustered decal that finds no region draws nothing; a light shines without that cookie or profile.
- A texture's version is `updateCount` together with `TextureSourceState`, because a reimport can keep both its identity and `updateCount`.

### Contracts

- Unity `Light` owns the bake type and output, the indirect multiplier and the culling mask. A script that changes one at run time calls `InfinityAdditionalLightData.NotifyNativeLightsChanged`, as a completed bake does.
- `InfinityAdditionalLightData` owns everything else: `LightSourceShape`, color, temperature, intensity and its unit and edit mode, range, spot angles, shadow casting, strength, biases, near plane, distance, filter and update mode, caster layers, cookie and IES, contact shadow, the diffuse, specular and volumetric weights, draw distance and its fade, and light layer.
- An additional-data component of a scene object registers under its host's entity id, so a module joins it to an engine snapshot such as `VisibleLight.light` with one table lookup. A value derived from a table's members, such as the longest local shadow distance, lives on the module and is versioned by the table's revision.
- Each visible light's `InfinityAdditionalLightData` is read once per camera from the light module's table into `LightContext.AdditionalData`, and each visible probe's `InfinityAdditionalReflectionProbeData` from the probe module's table; record packing, cookies, probes and shadow caching read them there and never call `TryGetComponent`.
- Atmosphere and light-list outputs are consumer inputs; producers do not prebind them as globals.
- Every light-loop consumer declares the z-bin and tile-mask buffers and binds them with `LightLoopInputs` (`LightLoopUniform`); reflection consumers bind `ReflectionInputs` (`ReflectionUniform`) independently.
- In the light loop, the cookie atlas and reflection probe atlas are declared and sampled only under `INFINITY_LIGHT_COOKIES` and `INFINITY_REFLECTION_PROBES` from whether the camera produced each atlas, with no stand-in texture (`InfinityShaderStripper` keeps both variants). `RasterReflection.shader` declares the probe atlas without the keyword: its pass records only when the camera produces the atlas.
- Light-context and reflection-context uploads are Transfer producers; replaced buffers retire after submit.

## 10. Shadows

Six sources can darken a surface. Each has one owner. For each light, `LightVisibility.hlsl` mixes the shadow map with baked visibility, then multiplies contact and analytic direct shadow:

| Source | Lights | Owner | Read by |
|---|---|---|---|
| Cascade shadow map: up to four splits (`cascadeCount`) in a 2×2 atlas | the first shadowed directional light | `ShadowAllocator` | surfaces, volumetrics |
| Local shadow map: one tile or six cube faces in a shared atlas | up to `maxShadowedLocalLights` | `ShadowAllocator`, `LocalShadowCache` | surfaces, volumetrics |
| Baked visibility | two Mixed + Shadowmask directional lights | Unity lightmapper | surfaces |
| Contact shadow, screen space | the sun, plus up to 24 local lights, largest on screen first | `ContactShadowPass` | opaque surfaces |
| Analytic direct shadow | every directional and local light | `AnalyticShadowContext` | surfaces |
| Analytic indirect occlusion | none: it multiplies indirect diffuse and environment specular beside AO | `AnalyticShadowContext` | opaque surfaces |

### Shadow distance and fades

A local light's shadow distance is `InfinityAdditionalLightData.shadowDistance` when positive, otherwise the asset's; a directional light always uses the asset's. Culling uses the longest distance in use, so no receiver keeps a shadow whose casters were culled. Two fades hand the realtime shadow over to baked visibility in the last tenth of that distance, whichever comes first:

- the receiver's view depth, resolved in the shader;
- the light's nearest point, resolved by the allocator into `LightRecord.misc.y`, with the light's distance in `misc.w`.

`MixBakedAndRealtimeShadow` joins them for surfaces. Volumetric fog and clouds apply only `misc.y`.

### Local tiles

The atlas is a quadtree (`ShadowAtlasLayout`) whose width and height are separate powers of two. Tile tiers and the cube cap follow the shorter side; atlas UVs and `_LocalShadowMapSize` carry each dimension.

| Light shape | Slices | Projection |
|---|---|---|
| point, sphere, line, tube | six cube faces | perspective |
| spot, pyramid | one | perspective |
| box | one | orthographic |
| rectangle, disk | one | a 120° cone from an apex behind the emitter |
| disk with a cone | one | perspective from the apex its rim defines |

`LocalShadowSliceGPU.momentParams.y` (`apexOffset`) carries the apex distance: PCSS measures blocker depth from the emitter plane, not from the apex.

Allocation is in this order:

1. A light with a complete cached tile asks for that tile's tier. For any other light `ShadowResolutionHistory`, keyed by light and camera, picks a desired tier from projected size, with hysteresis and a cooldown.
2. Every candidate is admitted at the smallest tier in score order until the light count or the atlas area runs out.
3. Admitted lights are upgraded in the same order, up to their desired tier.

A light packed below its desired tier is counted as downgraded, and a candidate without a tile as dropped (Rendering Debugger).

### Filters

`InfinityAdditionalLightData.shadowFilter` is the only authority for a light's filter. `castShadows` only switches casting. The asset holds the quality of each filter.

| Filter | Reads | Needs |
|---|---|---|
| Hard, PCF | depth atlas | |
| PCSS | depth atlas | an emitter with a size (`LightShapeUtility.HasPCSSSize`), else PCF |
| VSM, EVSM | half-resolution moment atlas from `ShadowMomentPass` | `INFINITY_CASCADE_SHADOW_MOMENTS` or `INFINITY_LOCAL_SHADOW_MOMENTS`, set only when the camera produced that atlas |

Surface filters compare each tap across the receiver plane of the **geometric** facet (`FacetNormalWS`), never the normal-mapped shading normal. Forward and translucent passes derive the facet from position derivatives, deferred shading from the depth neighbours. Volumetrics have no receiver plane and use one tap: a moment sample or one 2×2 depth comparison.

### Update modes

| `EShadowUpdateMode` | The tile is rendered | Stored in |
|---|---|---|
| `EveryFrame`, and every directional light | each frame | the frame atlas |
| `OnEnable` | when the light is enabled, its shadow parameters change or its tier changes | the cached atlas |
| `OnDemand` | on first use, on `RequestShadowMapRendering()`, and every frame while the light is packed at another tier than its cached tile | the cached atlas |

Cached tiles are copied into the frame atlas, so receivers read one atlas. A cached tile holds the casters as they stood at its last render: a caster that moves does not refresh it, and there is no dynamic overlay. The six faces of a cube are cached together or not at all.

### Mixed lighting

- Baked Indirect and Shadowmask are supported; Subtractive is not. Distance Shadowmask is the Quality setting.
- `Light.bakingOutput` of a visible light decides, for native lights only. Mesh state is not that authority.
- `LightContext.Build` gives the first two visible Mixed + Shadowmask directional lights slots 0 and 1 (`LightRecord.bakedVisibilitySlot`; `_MixedLightChannels` maps a slot to its Unity channel, −1 when empty). The geometry draw stores the two values in the sideband's G and B, and forward shading selects the same two from the renderer's own shadowmask.
- A third such light is counted and keeps realtime shadows only.
- Local lights never read the shadowmask. A Mixed local light has realtime shadows and baked indirect.
- In Quality > Shadowmask mode a light with a slot leaves renderers marked Static Shadow Caster out of its realtime shadow map, because surfaces take their shadow from the shadowmask. The record's `LightRecordFlags.MixedShadowmask` decides it, the same flag the shader reads. Every other light draws all its casters.

### Analytic occluders

`InfinityAnalyticOccluder` primitives (sphere, ellipsoid, capsule, box) are filtered by `ERenderingLayer`. Three bounds of one occluder stay separate, because they answer different questions: its geometry, its indirect influence (`indirectFalloffDistance`), and its direct influence, extruded along the lights (`directMaxDistance`). The last two each feed their own cluster index. Under `INFINITY_ANALYTIC_SHADOW`, direct shadow runs in deferred, forward and translucent shading, indirect occlusion only in deferred and forward. Indirect occlusion never touches direct light or emission, and direct shadow is never merged into AO.

### Contracts

- Cached depth-atlas tile copies stay raster: Unity `CopyTexture` forbids a partial depth-only copy.
- `ShadowCasterBounds` addresses a slot by light id and scene mask. A slot that was not queried for more than one frame is dropped. The live slot count stays within the queried lights times the scene masks used.
- A hit on the static half requires `staticGridRevision`, a hit on the dynamic half `dynamicGridRevision`, and both require the shadow pass revision and the light's masks; a local slot also requires its pose, shape, range and tile size.
- The returned bounds are the union of the two halves; a local query asks the dynamic half only when the static half has no caster.

## 11. Screen-space shading and subsurface

Screen-space passes publish per-pixel signals of the opaque depth, and deferred and forward shading compose them while they shade the pixel. Quality settings are in the Manual ([Screen-space effects](Docs~/Manual/screen-space.md)); the SSR and SSGI shaders list their kernels at the top of the file.

| Published signal | Producer | Works at | Stored as | What it feeds back as history |
|---|---|---|---|---|
| `SSRBuffer`, `SSRConfidenceBuffer` | `SSRPass` | trace full or half, the rest full | radiance; `R8G8_UNorm` (confidence, directional occlusion) | the temporal output, not the spatial passes after it |
| `SSGIBuffer`, `SSGIConfidenceBuffer` | `SSGIPass` | half, published full | irradiance; `R8_UNorm` confidence | `SVGF`: its first spatial pass. `TwoPhase`: its wide and its narrow spatial result, two separate histories |
| `OcclusionBuffer` | `RTAOPass` or `GTAOPass` | RTAO full or half, GTAO half; published full | `R8_UNorm` visibility | GTAO: the temporal output. RTAO: its first spatial pass, packed with the hit distance in `R8G8_UNorm` |

- Radiance and irradiance are premultiplied by their confidence and stored in the scene-color format, which has no alpha. A reader takes both textures: composition adds the premultiplied color as it is, and a reader that needs the radiance itself divides.
- A forward pixel's GBuffer is its surface proxy, so it is traced like a deferred one. SSR skips surfaces rougher than `Max Roughness`.
- Hit color is the previous frame's accepted, unsharpened color, read through `TemporalColorSource` (§13). A miss contributes nothing and leaves the environment in place.
- That color already contains the SSGI `Intensity Scale`. The scale therefore multiplies only the published signal, and while the SSGI history is valid the trace subtracts what the previous frame's scale added above 1: the filters and the histories stay in physical irradiance and bounces do not amplify themselves.
- `SSGIPass` reads `OcclusionBuffer` in `TwoPhase`, so ambient occlusion records before it.

### History

The previous frame's surface is shared: `HiZPass` keeps `HistoryDepthBuffer`, `GBufferPass` keeps `HistoryGBufferB`, and each effect rejects a history sample against both. No effect stores an age (R19). `ScreenSpaceCameraState` records what the last accepted frame produced. A signal's history restarts when that frame did not produce it, or produced it differently: another SSGI denoise mode, the other occlusion producer, or another occlusion trace resolution. For SSGI it also keeps the frame index, because each frame traces another pixel of the 2 × 2 quad and the history is read at the position it was traced at.

### Composition

`Shaders/Library/Lighting/ScreenSpaceLighting.hlsl` composes the signals with a surface. Deferred shading applies the diffuse line through its blend (§8):

```text
diffuse  = color · irradiance · materialOcclusion · AO · (1 − ssgi.confidence) + color · ssgi.rgb
specular = (rasterReflection.rgb + environment · (1 − rasterReflection.a)) · SpecularOcclusion(AO, roughness, NoV)
           · (1 − max(ssr.confidence, ssr.directionalOcclusion)) + ssr.rgb
```

- Ambient occlusion darkens only what SSGI and SSR did not replace; their hits are already lit and occluded.
- Directional occlusion counts every hit and confidence only the shaded ones. A hit that cannot be shaded (a back face, or no valid previous color) removes the environment behind it and adds no light.
- Both SSR weights fade to zero toward `Max Roughness`, so the handoff to the occluded environment has no edge.

### Ambient occlusion

One producer owns `OcclusionBuffer` in a frame. Ray-traced occlusion takes it when the pipeline records it, the asset, the Frame Settings and its Volume enable it, and the Unified Ray Tracing environment is ready with at least one instance; the first condition that fails is shown in the Rendering Debugger. Otherwise ground-truth occlusion takes it on a camera with temporal reconstruction, when the Frame Settings and its own Volume enable it. Unified Ray Tracing uses its hardware backend where the device supports one and its compute backend elsewhere, Metal included. Both producers share `AmbientOcclusionDenoise`. The scene it traces is in §17.

### Subsurface scattering

`RasterSubsurfaceScattering` records after forward shading, the last writer of a skin pixel's color and diffuse share R (§8). Two full-screen draws, admitted by stencil bit 2, extract `D = C · R` and blend `t · blur(D) + C · (1 − t · R)` over Scene Color, with t the profile's thickness, so exactly what was blurred is removed. R is a luminance share, so `D` also holds that share of the pixel's specular and emission (§16). A pixel whose profile is missing keeps its color.

The Volume owns the enable flag and the sample count; the pipeline asset owns the profiles, at most 15. `ShadingLookupTables` uploads them whenever one exists, because pre-integrated skin reads them without this pass.

### Contracts

- Screen-space reflection `Samples` is rays per pixel, 1 to 4, when `AdaptiveSamples` is off; adaptive sampling ignores it and requests 1 to 4 per reflective pixel, and a pixel gets fewer, down to none, once its tile's share of the ray budget is spent. `ResolveSamples` is the Poisson reuse count, not a ray count. There is no world-space ray length.
- Hit color is the accepted unsharpened previous frame. SSR temporal hysteresis for reconstruction variance stays 0.5.
- Only `_SUBSURFACE_SCREENSPACE` materials scatter, and they are Forward opaque. Profiles are 1..15 in the sideband; the material stores 0..14.
- Ray-traced occlusion selects `ComputeRayTracedOcclusion` or `RayTracingOcclusion` from its Unified Ray Tracing backend; its graph pass type stays RayTracing.
- Unity imports `VisibilityRTAO.urtshader` as compute and ray tracing subassets. Its `only_renderers` directive uses Unity 6.6's `dx12`, `vulkan`, and `metal` compiler identifiers.

## 12. Atmosphere, fog, clouds and translucency

### Atmosphere and sky light

| Fact | Authority | Not a source of it |
|---|---|---|
| physical atmosphere | `AtmosphericalProfile` on the pipeline asset; a missing profile or an invalid value throws | the Volume, a built-in default |
| sun | the camera's sun record; without a directional light the sky and its irradiance are black | |
| dynamic sky lighting | the enabled `SkyLight` with the highest priority, lowest entity ID on a tie | |
| environment of a preview camera | `PreviewEnvironmentSource`; previews run no physical atmosphere | the scene's sky light |

The sky SH stores radiance times the clamped-cosine band factors over π (1, 2/3, 1/4), so `SkyIrradiance` returns irradiance over π, as every stored irradiance of the pipeline does: a surface of albedo a reflects `a · stored`, and a constant sky of radiance L gives L. A frame-scope reader takes the last committed SH (`TryGetCommittedSkySH`), one frame behind the cameras.

Lengths are meters. Scattering and absorption are authored per kilometer and converted when they are bound.

A `SkyLight` changes the lighting the sky gives, never the scattering, and adds no surface variant: `ViewUniform` carries its diffuse and specular scale and its rotation as offsets from identity, so zero means no sky light.

| `ESkyLightSource` | Diffuse and specular come from | Sky background |
|---|---|---|
| `Atmosphere` | the physical atmosphere's SH and prefiltered cube | physical |
| `Cubemap` | the author's cubemap, prefiltered into its own slot of `AtmosphereSharedCache` | physical, or the cubemap with `overrideSkyBackground`; aerial perspective over opaque geometry is a separate switch, which T0 and fog do not follow |

Lookup tables, the aerial-perspective volume and cube faces are compute products. `ComputeAtmosphericSkyAndFog` applies sky and aerial perspective after opaque lighting and before anything translucent.

### Volumetrics

| | Volumetric fog | Volumetric clouds |
|---|---|---|
| Grid | froxels of 8×8 pixels | half internal resolution |
| Reads | light loop, shadow maps, the atmosphere's sky-view and aerial-perspective tables | light loop, shadow maps, the atmosphere's transmittance table |
| History | its own | its own |

Each records when its frame setting is on, its Volume component is active and its kernels exist, and only for a temporal camera (§13). Both take one shadow tap per light (§10).

### Translucent stages

After opaque lighting and sky, the frame records translucent depth, clouds, fog, their composite, and then the stages in this order:

| Stage | Scene behind the surface | In front of the surface | Also draws |
|---|---|---|---|
| T0 | through the blend, untinted | volumetric fog and aerial perspective, applied by the surface | |
| color pyramid | built from the image with T0 in it | | |
| T1 | refracted, from that pyramid | nothing | |
| T2 | through the blend, untinted | nothing | unlit materials and canvases outside the screen-space overlay |

Lit stages shade with the forward opaque model from the renderer's own baked data. They read no screen-space signal, because those exist only for opaque depth. Output is premultiplied under `Blend One OneMinusSrcAlpha` (`TranslucentShading.hlsl`):

- `rgb = coverage · (specular + emission + (1 − T) · diffuse + T · interface · refracted · baseColor)`
- `a = coverage` in T1, and `a = coverage · (1 − T · interface)` in T0 and T2, which have no refracted term.

Coverage is how much of the pixel the surface covers. The transmittance `T` is how much of its diffuse the scene seen through it replaces. `interface` is the share of light the base lobe lets through. An additive Shader Graph material blends `One One` instead and adds no fog in-scatter, because the scene behind it already carries it.

### Contracts

- The atmosphere compute shader uses one unit system, meters with scattering converted at bind; not both. Atmosphere tables are not produced with `Blit`, `SetRenderTarget` or `BuiltinRenderTextureType`.
- The per-camera view cache (sky-view table, aerial-perspective volume, sun buffer) keys on the atmosphere parameters, the sun direction and illuminance, the camera position quantized to 1 m and the exact unjittered view direction and projection. The aerial-perspective volume is aligned to the frustum, so turning in place regenerates it.
- Atlases that live across cameras and frames follow `AtmosphereSharedCache`: pending reservations, production marked by the queue observer of the recording pass (`MarkRecordedProduced` for the probe, cookie and decal atlases), unproduced reservations returned by `GraphFailed` (the local shadow atlas instead invalidates its unproduced tiles at commit), commit with the submitted frame, physical retirement after submit.
- Cross-frame keys are instance IDs, not per-frame record indices.

## 13. Temporal resolve and output

`UNITY_MATRIX_VP` is `Matrix_ViewJitterProj`. Depth and GBuffer are rasterized with it, so reconstruction from depth uses the jittered inverse. Motion vectors take their coverage from the jittered position and their velocity from unjittered clip positions. A `Matrix_*FlipY*` in this package means `GL.GetGPUProjectionMatrix` with `renderIntoTexture = false`.

### Choosing a backend

`TemporalReconstructionSystem` (`Runtime/Temporal/`) turns four asset settings (backend, mode, quality, sharpness) and the camera's `ETemporalCameraOverride` into one `TemporalFrameRequirements` in `PrepareCamera`. `CameraDimensionDescriptor` freezes internal and display size from it for the frame. Upscaling applies to every temporal camera, Game and Scene view. Previews and probe faces are not temporal.

An unavailable backend falls back to FSR, then STP, then Native, then none. A camera that forces `NativeAA` on a backend without that mode uses Native.

| Backend | Modes | Source | Private history | InfinityRP adapts |
|---|---|---|---|---|
| `Native` | NativeAA, Upscaling | this package | fractional sample count | |
| `STP` | both | the installed Core RP (`StpTaaF`) | encoded feedback, luma, convergence, depth and motion | the camera's current and last two committed views and projections |
| `FSR` | both | [AMD FidelityFX SDK 2.4.0](https://github.com/GPUOpen-LibrariesAndSDKs/FidelityFX-SDK/releases/tag/v2.4.0), FSR 3.1.6, in `Shaders/Pass/Temporal/FidelityFX` | frame info, lock, accumulation, luma | pre-exposure is 1, because exposure is applied after the resolve |
| `SGSR` | Upscaling | [Qualcomm SGSR for Unity 1.0.0](https://github.com/SnapdragonGameStudios/com.qualcomm.snapdragon.sgsr.for.unity/releases/tag/v1.0.0) | signed reactive feedback | jitter-free motion in the reference's direction |
| `XeSS`, `DLSS` | none | not integrated | | slots that name their platform requirement and always fall back |

A backend plans its own render scale, jitter phase count and mip bias. The bias reaches surface shaders and Shader Graph through `View_TemporalParameters.x` (`ViewTemporalMipBias()`), so no texture or sampler state changes.

### Shared textures

`TemporalReconstructionPass` resolves the inputs, the public history and the display target; a backend records its passes between them and keeps its private history. Both color textures use the scene's HDR format.

| Texture | Content | Read by |
|---|---|---|
| `TemporalHistoryColor` | unsharpened linear HDR at display size | the next resolve, `TemporalColorSource` for screen-space tracing |
| `TemporalOutputBuffer` | the display image; the same texture when sharpness is zero, otherwise a sharpened copy | post processing |
| `ReactiveMask` | R8, written by translucent stages; the first one clears it even when it draws nothing | the backend, when its planner asks for it |

FSR and SGSR sharpen with the same FidelityFX RCAS filter and strength curve. `TemporalColorSource` finds a hit in the previous frame's jittered space and subtracts the previous jitter to sample the unjittered history.

### Resets and resources

`CameraFrameState.ResolveHistoryReset` is the only writer of `EHistoryReset`, and passes read `resetsHistory` from `ViewContext`. A reset frame has zero jitter. A gap in the global frame counter resets a Game camera and never a Scene view, which repaints sparsely.

A shader import invalidates the resource revision. The next frame builds the kernel table and the temporal planner together and publishes both or neither, so a capability never describes other kernels than the ones that run. The inspectors use the same capability rules through their own preview planner.

### Output

`OutputPlan` decides once per camera whether post processing writes the camera target directly:

| Path | When | Post processing writes | After it |
|---|---|---|---|
| direct | nothing below needs a linear image | the camera target, encoded | overlay UI blends on the target, whose sRGB hardware decodes and encodes |
| linear intermediate | a debug view, wireframe, gizmos, a linear capture, or overlay UI on a target without hardware sRGB | a display-linear buffer | debug view, Editor overlays, overlay UI and capture, then one encoding draw |

- `PostCombine.hlsl` is the only implementation of exposure, bloom, grading, vignette and grain on both paths.
- Overlay UI records for a Game camera without a target texture. Screen-space camera and world-space canvases are T2 content (§12).
- A debug view replaces the linear image; it is not a second encoder. `DebugViewPassUtilityData` holds one table from `EDebugView` to its kernel and input keys, and a view without its input shows the Missing kernel. The pass and its kernels exist only in Editor and checked builds; `EDebugView` and the debug settings exist in every build.
- `ImportBackbuffer` brings the camera target into the graph; the pool never creates or releases it. HDR reads the active swapchain's format, gamut and paper white. Linear Rec.2020, PQ Rec.2020 and linear Rec.709 (scRGB) are separate encodings; HLG has no Unity gamut and is rejected. While HDR output is active the pipeline owns Unity's automatic tonemapping switch and restores it on exit.

### Contracts

- On the compute side the jittered reconstruction matrix is `Matrix_*FlipYJitter*`. Motion vectors are jitter-free; `SV_POSITION` uses the jittered view-projection, the clip positions used for velocity do not.
- A non-finite, behind-camera or off-screen motion result is encoded as the finite RG16F marker `(2, 2)` and rejected before temporal or screen-space history sampling. Temporal backends select motion and depth from the same surface sample; interpolating the marker with valid motion does not establish a valid history reference.
- History reprojection follows sampled UV. Backends whose reference uses previous-minus-current vectors receive the negated InfinityRP velocity. Invalid history has zero weight and only accepted samples may contribute.
- Public history is unsharpened linear HDR. Native blends in linear RGB. Each imported backend owns the space, weights and encoding of its reference accumulation. Display sharpening writes `TemporalOutputBuffer`.
- Native renderer-list draws use `unity_MatrixPreviousM` and skinned previous positions. The pipeline keeps no second native pose history, sets no property block for motion and never substitutes another camera's latest object pose.
- Encoded targets never alias `PostProcessBuffer` or `DisplayColorBuffer`. A later output draw encodes an already composed buffer and does not grade again. Read-only post bypass may alias its source. An overlay writer requires its own target.
- The backbuffer enters only through `ImportBackbuffer`; `RTHandle.SetTexture` is internal to Core RP; rebinding reallocates when the identifier changes. `ReactiveMask` has no standalone clear dispatch.
- Editor overlays depth-test against `DisplayDepthBuffer`, recorded only when an overlay needs it. The camera depth serves only at display size without jitter; otherwise `RasterEditorDisplayDepth` (Editor-only) redraws the frame's opaque depth lists (main, two-stage recovery, renderer list) on the display grid with the unjittered view (`CameraUniform.CreateViewUniform(unjittered: true)`) and restores the camera's view constants, so gizmo occlusion matches the unjittered silhouettes at every jitter phase. Resampling jittered depth cannot: the silhouette texels move with the jitter.
- `TAAConfidenceBuffer` is created only by the Native backend, in a frame whose capture requests confidence or `TAAReprojection`.
- Capture changes neither debug view nor history, unless its request locks history resets.
- The Scene view wireframe covers the opaque surfaces the depth passes draw, `MeshComponent` entities included, which Unity's wire overlay renderer list cannot see because they are not Renderers.
- `RasterEditorDisplayDepth(wireframe: true)` rasterizes the same opaque depth lists as lines (`RGRasterEncoder.SetWireframe`) into `SceneWireDepthTexture`, and `RasterSceneWireComposite` paints the lines onto the display color: Shaded Wireframe (`ESceneWireMode.Overlay`) keeps a line within 0.5% eye depth of the shaded display depth; Wireframe (`ESceneWireMode.Only`) replaces the image with the camera background and the lines, and the line depth is the gizmos' `DisplayDepthBuffer`.
- Unity turns `GL.wireframe` on around a Wireframe-mode Scene view render; `Render` switches it off for the whole frame and back on after submission (`EngineWireframeSuspension`), so every draw sees the state of a shaded view. A command-stream `SetWireframe(false)` while the engine state is on left the wire passes without lines on Metal. The engine state still reached a draw recorded at the start of the frame (a `beginContextRendering` callback), so the render graph also starts every raster pass outside a native group filled (`SetWireframe(false)`); a pass that draws lines enables them in its execute.
- Explicit Unity camera targets are imported by identifier.

## 14. Editor and capture

Windows, inspectors and debugger panels are specified in the Manual: [Editor](Docs~/Manual/editor.md) and [Rendering Debugger](Docs~/Manual/rendering-debugger.md). Automated Editor commands go through the CLI adapter under `Editor/Cli`. Its safety rules and the capture rules are in AGENTS §5.

### Diagnostics

Capture, the Rendering Debugger integration, the per-camera debug view, pass timings, the mesh backend override and the debug kernels of SSR, SSGI and TAA compile only under `UNITY_EDITOR || UNITY_ENABLE_CHECKS`. The static check `diagnostics` rejects their symbols anywhere else. A release build keeps only this:

| Kept | Why |
|---|---|
| `OutputPlan.debugOutput` (always false) and the `SSRParameters.debugMode` field (always 0) | the plan and the GPU record have one shape in every build |
| `RGDebugSession.captureEnabled` and the graph snapshot code | the hook of the Render Graph Viewer has no compile guard; only the viewer sets the flag |
| the classes and serialized fields of `LivenessMarker`, `TemporalValidationCamera` and `CameraMovement` | a scene keeps its script references; the behavior does not compile |

The frame loop reaches the rest only through `PipelineDiagnostics`. Its `BeginFrame` and `EndFrame` run outside the measured frame scope, its per-camera calls inside. A pass reads the active capture session itself where it has something to record.

| Observer | Attached by |
|---|---|
| `PipelineFrameObserver`, any number | the scenarios in `Runtime/Validation`, on load |
| `RGBuilder.executionObserver`, one `IRGExecutionObserver` | render-fault validation |
| normal-frame capture (`RenderCaptureService`) | fixed calls inside the dispatcher |

### Capture

`RenderCaptureService` copies a frame the camera renders anyway: graph passes write into staging the session owns, and a readback fetches it later. It does not replace `camera.targetTexture` and does not call `Camera.Render`.

- Producer, recorded and submission frames are `FrameContext` frames. `completionFrame` is `Time.frameCount` when the readback callback runs, which is another clock.
- Lighting is copied from `sceneColor.opaque`, before the translucent passes draw into the scene color.
- A beauty capture fails while the camera shows a debug view. `allowDebugView` records that view in the evidence instead, and the post buffer stays the post output.
- Two identical screenshots of a Game view that is not redrawing prove nothing about liveness. Use Play mode or a pair that differs.

## 15. Integration boundary

The ownership audit is [Docs~/Project/Audit/UnityIntegrationAudit.md](Docs~/Project/Audit/UnityIntegrationAudit.md). The rules that follow are the architectural boundary.

Native renderer content uses Unity culling and renderer lists. Custom mesh content uses `MeshWorld`. Ray tracing adapts native geometry through the public explicit-instance API of Unified Ray Tracing. Native renderer identity and custom draw generation are different. A mesh asset is not an instance identity. Native scene changes do not wait for a mesh-world revision.

Adaptive Probe Volumes are bound with Core RP's `ProbeReferenceVolume` APIs on the pipeline command buffer before the graph records. One integration owns initialization and cleanup. A material samples probes in world space. The pipeline does not upload a per-instance probe record for mesh content.

The asset's light probe system (`ELightProbeSystem`) is exclusive: Light Probe Groups, Adaptive Probe Volumes, or the pipeline's own Global Illumination (§17).

Shader Graph access is confined to `Editor/ShaderGraph/`. Runtime code does not reference Shader Graph internals. No other assembly uses an asmref, reflection into Unity internals, or a spoofed friend name for this purpose.

Custom VFX Graph outputs are unsupported. Transparent particle systems use the translucent renderer list.

### Contracts

- Shader Graph 17.6 keeps `Target` and `SubTarget` internal. The Infinity target compiles into `Unity.ShaderGraph.Editor` through the single asmref at `Editor/ShaderGraph/` and references Infinity by strings, which `static_check.py` checks. Runtime does not depend on it.
- Adaptive Probe Volumes are bound with `ProbeReferenceVolume.BindAPVRuntimeResources` and `UpdateShaderVariablesProbeVolumes` before the graph records; no graph encoder exposes a `CommandBuffer` for that bind. Enable and disable of an entity each pair with one unregister, including disable followed by destroy.
- Native renderer content keeps lightmaps, legacy probes, light-probe proxy volumes, shadowmask and motion on Unity renderer lists. `MeshComponent` never discovers or changes a renderer and stores no lightmap or CPU per-instance probe data.
- `ObjectFactory.componentWasAdded` adds additional data with Undo when a native camera, light or wind zone is created, and the camera inspector prepares its data.
- The light inspector binds `InfinityAdditionalLightData`, and the native `Light` only for the facts that one owns (§9). For a Light without the component it offers to add it. An edit records the component and the native Light in one Undo group, since the mirror changes with it. Existing projects move with `Tools/AssetUpgrade~`.
- Staged Infinity edits open one Undo group per edit or coalesce continuous drags while the same `hotControl` and Undo group stay active.
- Editor load, reload and scene save do not regenerate hidden data.
- Terrain sector regeneration is an explicit inspector action with Undo and prefab tracking.
- Unified Ray Tracing's explicit-instance API is owned frame-once by `RenderContext.rayTracing` before the camera loop. Its tracking is incremental: mesh-world instances follow the world's revisions, native ones `NativeRendererTable`, and scratch buffers retire through `FlushRetired`.
- Hardware ray tracing can drop the instances of a destroyed Mesh and reuse their handles at once, so a sync retires every record whose Mesh is gone before it adds an instance.
- Instance handles are opaque (the compute backend obfuscates them, negative values included), so a handle is valid exactly while its instance is tracked and no handle value is a sentinel.
- Importing a model, SpeedTree or Mesh main asset updates its Mesh objects in place, invisible to reference tracking and to the backend's BLAS cache keyed by EntityId, so `MeshImportNotifier` advances an import epoch and the next sync calls `ClearInstances()` once and registers every instance again.
- `InfinityRenderPipelineRayTracingShaders` holds serialized shader references, and `RayTracingResourcesStripper` strips them in Player builds when ray tracing is disabled across active pipeline assets.
- Valid hardware ray-tracing assets that are not yet integrated are kept.
- `SupportedRenderingFeatures.active.rendersUIOverlay` is true. Custom VFX Graph outputs stay unsupported: no friend-assembly shim and no Package Cache patch.

## 16. Limits present in the source

These are properties of the current implementation that no subsystem section states, not a verification record. [Docs~/Project/Status/FeatureStatus.md](Docs~/Project/Status/FeatureStatus.md) states what has actually been executed. None of them is hidden behind a fallback, a disabled pass or a dummy resource.

### Native renderers and `MeshComponent`

| Topic | Native renderer | `MeshComponent` |
|---|---|---|
| Shader Graph Unlit and Decal materials | drawn | not drawn: they have no mesh-instancing path |
| Receive Shadow | — | stored on the entity, and no pass reads it |
| Occlusion | Unity's culling | Hi-Z under GPU Indirect only. CPU Direct tests no occluder and submits instances Hi-Z would reject; depth testing hides them, so only the draw count differs |
| Translucent order | drawn second, sorted on its own | drawn first, by priority, then back to front. The two lists have no order between them |
| Static Shadow Casters of a directional light with a baked-visibility slot, in Quality > Shadowmask mode | left out of its realtime shadow map (§10) | always drawn |
| Wind displacement | mesh bounds stay, so a large displacement can be culled at the screen edge | bounds grow with the displacement |
| Wind motion vectors | only with `MotionVectorGenerationMode.Object`: Unity 6000.6.11f1 (Direct3D 12) ignores the material override tag `AlwaysRenderMotionVectors` in `Camera` mode (`MaterialRouteUtility` still sets it) | enters the motion pass itself |

Visibility is evaluated once per view batch by CPU `MeshCellCullingJob`. Under GPU Indirect, occluded views add a GPU Hi-Z pass (`ComputeMeshView`) that tests surviving entities against the depth pyramid without re-evaluating frustum planes or LOD. A view whose pass table splits across State-key passes on GPU Indirect and `TranslucentColor` passes on CPU Direct consumes the same CPU batch culling output in both.

### Materials

- The material conversion wizard reports the source maps Surface cannot represent: metallic-gloss and HDRP mask packing, detail, height and parallax maps.
- Shader Graph scene depth is available in decal graphs, scene color in T1, and the fog node returns no fog. Graph motion is rigid.
- Surface tiles every map by `_BaseMap_ST`. Transmission is thin-sheet diffuse transmission; there is no thickness-dependent volume transmission.
- Pre-integrated skin replaces the cosine of point, spot and directional lights only; rectangle, disk, line and tube emitters keep the Lambert response.
- Hair is the Fiber model shaded forward, with no deep-opacity self-shadowing; its GBuffer proxy carries a view-facing normal, so SSR, SSGI and occlusion treat a hair pixel as a surface facing the camera.
- The terrain add pass contributes the weighted base color of its layers only and applies no decals; the first pass owns normal, roughness and metallic of a terrain with more than four layers.
- Unity Terrain does not set `_NORMALMAP` or `_MASKMAP` on `InfinityPipeline/TerrainLit` on its own when layers carry normal or mask maps (observed on `Scene_Landscape`: six normal-mapped layers leave only `_TERRAIN_INSTANCED_PERPIXEL_NORMAL` active); `InfinityTerrainLitGUI` updates those keywords during layer editing.
- `_StencilRefGBuffer` defaults to the deferred reference; a Forward material whose route was set by script without `ApplyPassState` is shaded by deferred and then by forward until its pass state is applied (the inspector and `Tools/AssetUpgrade~` apply it). The image is the forward result; the cost is one deferred evaluation per such pixel.

### Decals

- Direct GBuffer decals soft-blend albedo and metallic after the geometry draw. Roughness, specular and the octahedral normal stay unless Replace Normal clip-replaces the affected channels (`RasterDirectDecalReplaceAPass` / `RasterDirectDecalReplaceBPass`, split because Unity 6.6 ShaderLab rejects per-target property `ColorMask [_Prop] <rt>`). Use the DBuffer target for soft roughness and specular. Unity 6.6 ShaderLab rejects the dual-source blend factors needed to preserve coverage and write the GBuffer alpha channels in one draw per target.
- Direct decals keep the indirect diffuse of the surface beneath. DBuffer and clustered decals apply before indirect diffuse is stored.
- Clustered decal maps are resampled into square array slices of one resolution and sampled trilinear with repeat wrap: a map's own filter and wrap modes do not reach clustered decals, and a map without mips aliases in the smaller mips of its slice. A Shader Graph decal cannot be clustered.

### Wind

- Cached local shadows (`OnEnable`, `OnDemand`) keep the deformation of the frame they rendered; directional and every-frame shadows follow it.
- Normals are not deformed. Ray tracing (RTAO), Scene-view picking and the selection outline see the undeformed mesh.
- Static batching bends batched meshes about the world origin (the Render Pipeline Wizard clears the flag).
- Wind time wraps every 4096 s, one visible step.
- LayeredSurface, Hair and Shader Graph have no wind.

### Lighting and shadows

- In Quality > Shadowmask mode volumetric fog and clouds read the realtime shadow map of a directional light with a baked-visibility slot, but not its baked visibility, so native Static Shadow Casters cast no shadow from it there. Distance Shadowmask is not affected.
- Forward shading tests each renderer's own light channels; deferred shading uses all channels when the asset disables Rendering Layers.
- Indirect irradiance in the geometry draw is baked or the global illumination field (`EnvironmentIrradiance`: lightmap, APV or field, probes or sky). The pipeline asset has no Baked / APV / SSGI / ray-traced irradiance enum, no half-resolution irradiance target, and no keyword that strips the geometry write. Screen-space indirect diffuse still replaces the occluded indirect term inside deferred and forward shading. It is not that project mode. Lightmaps stay in effect.
- Deferred occlusion and SSGI scale the whole indirect term in the blend.
- Screen-space scattering extracts diffuse as Scene Color times its diffuse share, so a scattering pixel's specular chroma enters the blurred diffuse in proportion to that share.
- The forward diffuse share is 8-bit. Screen-space scattering and the `DiffuseRatio` debug view are its only readers. A deferred pixel stays at 0, so scattering does not use it.

### Ray tracing

- Loading the ray tracing shaders in a Player is unverified.
- Ray tracing adds `GraphicsBuffer.Target.Raw` to the index and vertex buffer targets of every traced mesh, on both backends: CoreRP's `ComputeRayTracingAccelStruct` and the geometry table (§17) read them raw. Unity then marks an imported FBX mesh subasset dirty in memory; such a subasset has no save path and its file stays byte-identical. The pipeline never clears the flag. Whether an editable `.asset` mesh is rewritten on the user's next save, and whether a non-readable mesh in a Player can recreate its buffers with the flag, are unverified.

### Global illumination

- The Shadow Map backend refreshes one light per frame, so many moving lights take turns. A native occluder whose `ShadowCaster` pass does not project with `_ShadowCasterViewProj` is drawn at the wrong place in its views.
- Every level of a native `LODGroup` occludes and is traced at run time; the bake keeps the finest level only.
- The material capture covers the composed Surface and LayeredSurface shaders. Any other material keeps its color constants on its surfels. A map is filtered over the surfel's footprint in uv0 units, before the material's own scale and offset.
- A probe reads distant surfaces as the mean of a cluster of 2 to 8 surfel spacings: a small patch of strong direct light is as bright as it should be but spread over its cluster, and a lamp turned on after the bake is spread over the surface around it until the next bake or runtime trace. Mobile's lists of 32 sources, and scenes with far more surfaces around a probe than its list holds, spread it farther.
- Up to three walls keep a probe cell's light apart; beside a jog in a thin wall and in corners sharper than about 45° some light can still pass or lack, a riser of open stairs can lose its last probe and read black, and synthesized pages have only the probes' 4×4 depth moments, which leak beside thin walls.
- L1 does not tell a lamp from half a sky. The second order it is taken to imply fits a lamp, so a surface facing away from an open sky reads up to 0.3 of the probe's mean radiance too much.
- Runtime surfels bounce direct light and sky only: they take no probe feedback, and their color is the material's constant. Two instances whose IDs share their low 7 bits merge their surfels in a cell.
- A cooked page traces at run time only into the pages its bake reads. A cooked brick that was traced again keeps its baked validity, relocation and cell classes.
- Synthesized pages have one brick level, no seams and no reflection captures. Refinement and seams do not cross from one volume to another.
- Reflection captures show diffuse surfel radiance: no glossy interreflection, and there is no ray-traced reflection pass. There are no second-order probes. Fog and clouds keep the sky ambient.
- The solver reads the sky SH that a camera last committed, projected at that camera's altitude.

### Frame and graph

- Several recorded passes can contain no draws (`RasterDBuffer` without a DBuffer shader, `RasterLocalShadow` without local casters). Frame Debugger may omit them. Cascade shadows still bind their target when the draw count is zero.
- Hi-Z, half-resolution geometry, lookup tables, light masks and the screen-space producers are async-eligible where the device allows. Overlap has not been measured.
- The graph compiler does not hoist async-eligible work ahead of its record position, so SSR and SSGI, recorded after the shadow window and before deferred shading, cannot overlap the shadow window on an async device; recorded ahead of the shadows they cost Scene_Spazon about 7 ms of GPU time on a device without async compute. Hoisting belongs to the compiler once an async device measures a gain.
- Custom depth is not allocated. A user pass that only marks pixels uses stencil bits 3–7. A depth target for marked renderers is not created.
- A pipeline without `EFrameFeature.TemporalReconstruction` does not jitter, but the history of the features it records still runs: `CameraRenderPolicy.temporal` decides that history, not the capabilities. Only the desktop pipeline runs today.
- Per-camera state of a pipeline is an extension of `CameraFrameState` created on first use, but the desktop pipeline's extensions (`LightingCameraState`, `AtmosphereCameraState`) are declared in the frame infrastructure (`Runtime/Pipeline/Context/`), which therefore names `ShadowUniform`, `LightLoopUniform` and `CombineLutCache`. `pipelinebase` lists these as the allowed exceptions.
- The shared atmosphere cubemap, its prefilter and the sky SH are produced at the camera's altitude, but `AtmosphereIBLKey` holds none: cameras at different altitudes in one frame share whichever produced the key first, and a camera that only climbs keeps its environment.
- Combine LUT writes Rec.709 linear and dispatches only when the grading key changes. The key holds only film and grading parameters: no output setting reaches the LUT shader.

### Editor

- The light and reflection-probe complexity views count clustered-loop visits, not lights that shade the pixel.
- The Scene view wireframe draws the opaque depth lists only: translucent surfaces and renderers whose shader has no `RasterDepthPass` have no lines, and its line color is Unity's default wireframe color, not the Preferences value.
- Unity Prefab Overrides can apply or revert the native Light and its additional data independently. Rendering reads only the component; a reverted native override leaves the mirror stale for Unity's culling and the lightmapper until the next component edit.
- Light editor transaction rollback uses Unity's group-wide Undo API. Newer groups recorded by reentrant callbacks can be within the rollback range.
- Image-regression baselines are per graphics API, not per GPU vendor, and are absent until recorded on a verified Editor.
- Validation scenes for decals, local lights and translucency have shown sky bands, dark triangles and cube blotches. The cause is not established.
- With the Scene view and the Game view both rendering, `infinity_cpu_markers_start` counts managed allocations inside whichever marker is on the stack.
  - The 2026-11-18 Scene_Spazon probe, Release, warmup 120, sample 30, recorded Game 1 and SceneView 7 allocations per call on GPU Indirect, camera still and moving, and Game 71 and SceneView 7 on CPU Direct. The longer CPU record covers more of the same profiler walk, which is why its Game count is higher.
  - Every stack is `ProfilerSession::EnablePlaymode` → `ScriptingProfiler::WalkScriptingMetaData` → `mono_string_new`, or `NativeInputSystem.NotifyBeforeUpdate`. A Game-only probe's steady windows are 0, and `nativeSubmitAllocations` is 0.
  - `EmitWorldGeometryForSceneView`, `CreateGizmoRendererList` and `Handles.ShouldRenderGizmos` remain Editor calls on the Scene-view path; they are not the owners of these bytes.

## 17. Ray tracing scene and global illumination

Both are frame-scope work (§4): they belong to no camera and record before the first one. Authoring is in the Manual ([Global Illumination](Docs~/Manual/global-illumination.md)). The engine-free half, `Runtime/GlobalIllumination/Core/` and `Editor/GlobalIllumination/Core/`, runs its tests without Unity (`Tools/GlobalIllumination~`).

### Ray tracing scene

`InfinityRayTracingEnvironment` keeps one acceleration structure with the mesh world's visible entities at level 0 and the native renderers. Beside it are tables a kernel reads to resolve a hit (`RayTracingGeometry.hlsl`), all indexed from the instance ID, which is the instance's slot:

| Table | Holds | Uploaded when |
|---|---|---|
| `RayTracingInstanceRecord` | layers, surfel owner, flags (cooked geometry, two-sided), geometry bases, the material's color and emission constants | a record changes. A material is read when its record is built; `MaterialChanges.Notify` rebuilds them all |
| `RayTracingInstanceTransform` | `localToWorld` | an instance moves |
| `RayTracingGeometryTable` | object-space positions per mesh and triangle indices per submesh, copied on the GPU from the mesh's own buffers | the first instance that uses it appears |

| Instance mask | Mesh entities | Native renderers | Traced by |
|---|---|---|---|
| `0x01` | all | all | RTAO, with every bit |
| `0x02` static, `0x04` dynamic occluder | `AffectIndirect` and `CastShadow` | casts shadows; static when it is a static shadow caster | light visibility |
| `0x08` transport | `AffectIndirect` | static shadow casters that cast shadows | transport |

Cooked geometry is the static part of the transport set, which is what a bake reads. `RayTracingScenePass` uploads, copies and builds in the frame-scope graph when global illumination may trace; otherwise the first camera pass that traces builds the structure. Slots, geometry ranges and replaced pools are reused only behind the reuse fence.

### The field

A cooked volume holds pages of 32 m on a world-aligned grid. A page holds bricks of 5³ probes and the surfels of its surfaces. Each frame light goes round once, within budgets:

```text
lights · visibility + probe feedback + sky  →  surfel radiance  →  probe moments  →  receivers
                       relight, cluster means             gather
```

| Fact | Stored as |
|---|---|
| probe radiance | linear moments (L0, L1) per color channel, `R16G16B16A16_SFloat`. Every filter works on the moments, so hardware may interpolate them; the evaluation then adds the zonal second order L1 implies, since two bands turn negative behind a strong light (`EvaluateProbeMoments`) |
| probe depth | mean and mean square of the hit distance, 4×4 octahedral `R8G8_UNorm` |
| cell walls | per probe cell, up to three planes of surfaces that keep its probes from seeing each other, and for each part they cut the cell into the probes to read there (`CellWallBake`, `CellWallRecord`): the depth moments of a probe beside a thin wall cannot tell its sides |
| transport | per probe, a list of `ProbeSourceRecord`: a surfel, a cluster or the sky with the number and the mean direction of the rays that met it. A runtime surfel is named with its slot's generation, and a source of another generation absorbs |
| surfel cluster | the mean radiance of surfels of one facing that see each other, in voxels of 2, 4 and 8 surfel spacings, averaged after each relight. Lamps cluster apart |
| light visibility | one run per (page, light), at most 64 per page: a weight per surfel, valid for one `ResolveVisibilityHash` |
| surfel material | diffuse reflectance and emission, evaluated by the surface shader itself (`RasterSurfelCapturePass`), in the bake and after a material change |

A probe's transport is traced with 16 rays per entry of its list (`GatherSamples`). All rays that meet the same thing make one source, so every surface weighs its exact solid angle: a source per direction instead would miss a small bright patch or multiply it. A ray names a surfel or, with distance, a cluster about as large as one source's share of the sphere. When a list is full, the clusters that fewest rays meet replace what they hold; lamps and the sky keep their place (`ProbeSourceMerge`).

A surfel holds the surface of one owner, a renderer's submesh, and a hit reads only surfels of its owner; without one nearby it absorbs. The payload numbers owners within its volume. Resident surfels and ray tracing instances name them by `SurfelOwner`, computed from the renderer's entity ID, so any volume and the ray tracing scene agree.

A probe whose lattice point lies on or in geometry moves at most 0.45 spacing, off the surface or out through the nearest wall, else it is invalid (`ProbeStaticBake`). Grid-snapped levels put many probes on walls.

The profile (`EGlobalIlluminationProfile`) fixes probe spacing, sources per probe and the largest pools. `GlobalIlluminationCapacity` lowers them to what the volumes in the directory can need.

### Page life

| Stage | A page enters it when | Read by |
|---|---|---|
| transport resident | it, or a page that reads it, is among the nearest to the viewers of the last 8 frames. Each view is its own `Render` call, so one call's cameras would move the set back and forth | the solver |
| shading | it and every page its sources read are resident and were relit once | the solver |
| published | all its bricks were gathered, in an earlier frame | receivers, probe feedback, reflections |

- Relight and gather serve first the pages that owe a complete pass, then the page whose last pass is oldest, and continue a page where its last share stopped (`PageWorkSchedule`). No budget is ever exceeded to finish a page.
- `GlobalIlluminationModule.solveIndex` is the module's clock: every version, turn and stamp compares it. `Time.frameCount` is shared by `Render` calls and frozen in Edit mode.
- The page, dependency and run records of every resident page are rewritten each frame, so an abandoned frame needs no repair.
- Seams between brick levels run after the gather, for every page a gathered brick touches, also across the faces of pages of one volume.

### Light visibility

One occluder set serves the bake and both runtime producers: the occluder masks above, filtered by the light's culling mask and caster layers. The bake cooks its static part.

| Producer | Chosen when | Per frame |
|---|---|---|
| Ray (`GlobalIlluminationVisibility.urtshader`) | hardware ray tracing is ready and the asset enables it | runs of any light, up to the surfel budget |
| Shadow Map (`GlobalIlluminationOccluder` mesh pass, `ShadowCaster` of native renderers) | otherwise | one light, at most six views in a transient atlas, up to the same budget |

A moved light, an edited static entity or a changed occluder (`VisibilityDirty`, conservative) makes a run stale. A stale run keeps its weights until a complete sweep replaces them; a run that was never produced weighs nothing. Cooked values are taken as stale where an occluder the bake did not see may shadow them.

### Runtime transport

With a transport budget, hardware ray tracing traces the gather sources of changed bricks again (`GlobalIlluminationTransport.urtshader`), along the rays the bake traces. `BrickTransportTable` holds a brick as Valid, Stale (transport geometry changed within its reach, or a material there began or ceased to emit) or Unproduced. Unproduced bricks go first; stale ones take turns, the longest waiting page first, so constant motion starves no brick.

- A hit on cooked geometry in a cooked page takes the nearest cooked surfel of its owner on the hit's side of the object, else one of an owner the volume cannot reference (another scene's renderer). Any other hit finds or allocates a runtime surfel, keyed by cell, facing axis and instance, whose constants the first hit of a frame writes again. A slot unused for long enough is freed and its generation advances.
- A surface point's page and cell are chosen in front of the surface (`PageAddress.SurfaceBias`, `GI_SURFACE_BIAS`), for surfels and hits, in the bake and the shader. Otherwise a floor on a page face would lose its hits to the page below.
- With Synthesize Pages, `PageSynthesis` adds the pages within two pages of a viewer that no volume cooks, and drops one half a page farther out. All their surfels are runtime surfels. They publish only after every brick was traced and gathered.

### Readers

- **Surfaces** sample it in `FetchBakedLighting` under `GLOBAL_ILLUMINATION_L1`, in the place of the probe volumes, from the first committed frame on (`fieldPublished`). A Fast cell is one hardware sample. A Boundary cell weights its corners by validity, the cell's walls, depth moments and facing (`ProbeInterpolation` is the reference), and yields nothing when no corner may be seen. A position outside the published pages goes on to the light probes and the sky.
- **Reflections**: the bake places captures and binds each texel to a surfel. Up to 32 near the viewers are relit from the surfel radiance the gather reads, and enter the probe atlas as `ReflectionCubeSource`s below every authored probe.
  - 烘焙记录保存六条轴向射线确定的房间边界。Projection Box 沿用这个边界做视差校正。`GlobalIlluminationModule` 发布时独立构造 Influence Box，混合带宽取最短半轴的四分之一，上限 1 m。普通探针和 Raster Reflection Volume 保留原有衰减。
  - `ReflectionRoomWeight` 先按原始接收点裁剪，剔除和着色都只允许 0.1 mm 的深度重建误差。只有射线命中、朝向房间内部且面向捕获点的表面能按法线分量使用外侧混合带。射程终点和切向表面保持内侧衰减。六条射线无法描述盒内额外的隔断或任意斜墙。
  - 盒面判定用几何法线，反射方向和光场采样偏移沿用着色法线。启用反射时，`EnvironmentSpecular` 用接收点光场沿反射方向的低频辐亮度补足剩余权重，即使视锥中没有探针。Forward 和 Translucent 复用已有采样，Deferred 和有光照贴图的表面按需查询。被墙完全遮住的单元返回零，无光场数据或关闭反射探针时才用天空。

### Contracts

- An explicit Ray backend, a transport budget or Synthesize Pages without ready hardware ray tracing is a configuration error: reported once, the module stages nothing and receivers stop sampling. No other backend takes its place.
- A volume whose asset is missing, invalid, of another profile layout or payload format, or whose page another volume holds, contributes nothing and is counted.
- Nothing is staged before a camera has committed the sky SH. No residency is published without its upload, and a page never publishes with cleared probes.
- A page-table entry is trusted only when the slot's record holds the same coordinate and a resident flag.
- Freed slots, ranges and generations return only behind the reuse fence. A reflection slot is reused only after the frame commits, since that frame's cameras still filter it.
- The bake cooks what the runtime would compute: the same rays, light sampling (`VisibilityBake.SampleTarget`), quantized light hash, materials and two-sided rule. A change to one side changes the other.
- A script that changes a material at run time calls `MaterialChanges.Notify`; each reader keeps its own cursor.
