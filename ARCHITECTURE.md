# Infinity Render Pipeline — Architecture

This document describes the implementation in this package. Its **Contracts** subsections are normative: they are the invariants each subsystem keeps. When the implementation changes, revise the affected statement. Do not append iteration notes. The text outside Contracts holds what no single file shows: ownership, clocks and order, encodings and constants shared by C# and HLSL, selection rules, and reasons the code cannot state. What one file shows stays in that file, as code or as its comment. Principles, design rules, conventions and the work method are in [AGENTS.md](AGENTS.md). Authoring is in [Docs~/Manual/index.md](Docs~/Manual/index.md). Verification state is in [Docs~/Project/Status/FeatureStatus.md](Docs~/Project/Status/FeatureStatus.md). Archived plans and receipts under [Docs~/Record/History/](Docs~/Record/History) are evidence, not a specification.

## 1. System

The target graphics APIs are Direct3D 12, Vulkan, and Metal. FeatureStatus states which of them have run.

InfinityRP is a Scriptable Render Pipeline in two layers. `InfinityRenderPipelineBase` (`Runtime/Pipeline/InfinityRenderPipelineBase.cs`, with HDR output ownership in `HDROutputState.cs`) derives from `RenderPipeline` and owns the render context and the frame: global graphics state, `Render`, camera preparation and culling, graph execution, submission, frame transactions and disposal. `InfinityRenderPipeline` (`Runtime/Pipeline/InfinityRenderPipeline.cs`) derives from the base, owns its passes (one instance of each pass class, built at construction) and overrides `RecordCamera`, the base's only hook. A derived pipeline hands the base constructor its `PipelineCapabilities` (`Runtime/Pipeline/Context/`): the features it records, the producers every camera must produce, whether its graph may use the async compute queue, and its mesh pass table with the entry whose members cast shadows. `InfinityRenderPipeline` records every feature with async compute, requires Depth, GBuffer, DeferredShading and Display, and registers the nine passes of `InfinityMeshPasses` (`Runtime/Pipeline/PipelineIDs.cs`); `TestRenderPipeline` (`Tests/Editor/`) records depth and presents it with its own depth and shadow table, a second reader of the base API that is compiled and never instantiated. A camera frame collects Unity culling results, builds an Infinity light context, records a render graph, executes that graph, and submits the scriptable render context.

Two geometry paths share the frame:

- Native renderers are submitted with Unity `CullingResults` and `RendererList`s, shadow lists created from `ShadowDrawingSettings`. Lightmaps, legacy probes, light-probe proxy volumes, shadowmask and motion data stay on those renderer lists. Camera renderer lists are built only by `CameraRendererLists` from `RendererListParams`; the asset's instancing flag sets `DrawingSettings.enableInstancing`; Unity 6000.6 removed dynamic batching from `DrawingSettings`. A renderer list is created after culling only when a live pass consumes it, and submitting a list this graph did not create for the pass throws.
- `MeshComponent` instances are entities of `MeshWorld` and are submitted through `RGMeshDrawListHandle`. A mesh component does not discover or modify a `Renderer`.

The package owns the render graph, the physical resource pool, image history, the mesh world and its GPU entity columns, light records, shadow allocation and the atmosphere profile. Unity owns the device, command submission, fences, native culling and the Volume manager.

Three contexts carry that state, one per clock. `RenderContext` (`Runtime/Pipeline/Context/`) is the pipeline-lifetime root: the resource pool, the scene world, the render graph, the shared atmosphere cache, Adaptive Probe Volumes, the `CameraStateTable` and the pipeline-wide frame transactions, built in that dependency order and disposed in reverse. `FrameContext` holds one `Render` call's engine facts: the scriptable render context, the frame number (`Time.frameCount`, read once), the realtime clock (`Time.realtimeSinceStartupAsDouble`, read once; it advances in Edit mode and ignores time scale) and the shadowmask mode. Capture reads that frame from the `FrameContext` passed to `PipelineDiagnostics.BeforeCamera` and counts a player frame once. The number is not stored on `CameraSetup`. A Game view repaint of the same frame is not another frame. `ViewContext` is one camera's record input, flattened from its `CameraSetup`, its `SceneCullingResults` and the frame context.

### Contracts

- The base, in every file that declares it, and `Runtime/Pipeline/Context/` name neither `InfinityRenderPipeline`, its `InfinityMeshPasses`, nor a pass type; the frame reads only the listed pass-domain types (camera culling, the output transform and its decision, shared shader IDs, screen-space mode, and the camera state's combine-LUT cache, temporal color view and shadow and light-loop constant buffers, §16) (`pipelinebase`).
- The root forwards nothing and no subsystem refers back to it. A pass is a class the pipeline constructs once and never names the pipeline or the root: per-camera facts come from `ViewContext`, services and the passes it calls through its constructor (`passroot`). Nothing keeps a `ScriptableRenderContext` past the `Render` call that received it.
- Hot paths are structs and Burst jobs with an explicit `Allocator` (`Persistent`, `TempJob` or `Temp`), chosen by the last reader as AGENTS R17 orders the classes. `unsafe` is limited to native containers and culling jobs. Burst jobs do not capture managed delegates.
- `MeshDrawCommandKey`, `BufferDescriptor` and `TextureDescriptor` use field-level `Equals`; `GetHashCode` only accelerates lookup. Filter, grouping and sort are three operations, not one hash. Sort keys saturate signed and unsigned 16-bit segments before packing; silent truncation is not saturation.
- Steady state allocates no managed memory inside `Render`: after warmup, with fixed object counts and a fixed feature set, for stationary and moving objects, and for every camera of a frame, Scene and Game views together. Growth, registration, feature toggles and requested diagnostics are outside that path. The measurement counts `GC.Alloc` per `Render` call and reports it per camera type; an allocation inside a Unity Editor API is Editor-only and is listed in §16 with its call stack. A resource the compiled shader variant does not sample is not bound. Reuse does not shorten recording, submission, cancellation or completion ownership.

## 2. Layout

| Path | Assembly | Owns |
|---|---|---|
| `Runtime/` | `Unity.RenderPipelines.Infinity.Runtime` | Pipeline base and the desktop pipeline, passes, mesh and light pipelines, volumes, components |
| `Editor/` | `Unity.RenderPipelines.Infinity.Editor` | Inspectors, menus, Infinity Shader importers, stripper, validation |
| `Editor/Cli/` | `Unity.RenderPipelines.Infinity.Cli.Editor` | Command adapter, compiled only with `INFINITY_UNITY_CLI` (com.unity.pipeline ≥ 0.8.0-exp.1). Command declarations depend only on `Unity.Pipeline.Attributes` from that package. |
| `Editor/ShaderComposition/Core/` | `Unity.RenderPipelines.Infinity.ShaderComposition` | Engine-free composition compiler (`noEngineReferences`): parser, resolver, material layout, pass specializer, snapshot hashing |
| `Runtime/Validation/` | `Unity.RenderPipelines.Infinity.Validation` | Validation scenarios; the assembly constraint is UNITY_EDITOR or UNITY_ENABLE_CHECKS |
| `Editor/ShaderGraph/` | Compiled into `Unity.ShaderGraph.Editor` by one asmref | Shader Graph target only. It refers to Infinity by strings |
| `Shaders/` | `Unity.RenderPipelines.Infinity.Shaders` | HLSL library, compositions (`.infinityshader`, `.infinityshaderlib`), compute shaders |
| `Tests/Editor/` | `Unity.RenderPipelines.Infinity.Tests` | EditMode tests and `TestRenderPipeline` |
| `Tools/` | None | Offline checks, texture-view generation, refresh and capture scripts; `Tools/*~` folders hold offline and one-time tools Unity does not import (the composition harness, the asset upgrade) |

Runtime code is grouped by owner: Core, Scene, Mesh, Terrain, Material, Lighting, Atmosphere, RayTracing, RenderGraph, GPUResource, Volume and Pipeline in the runtime assembly, and the validation scenarios in their own assembly. Dependencies point down: Core holds only neutral types (geometry, device conventions, entity identity, documentation links), GPUResource depends on Core, RenderGraph on GPUResource and Core, material routing (`InfinityTech.Rendering.MaterialPipeline`) on neither, and the mesh mechanism (world, pass caches, backends, culling contexts, draw lists) on those layers but not on the pipeline; mesh shader IDs live in `MeshShaderIDs`. A shader property name has one C# ID: a pass binding lives in its pass's `*UtilityData` class, a name several passes bind lives in `PassShaderIDs`, and camera matrices in the `ViewUniform` record. Material routing notifies mesh components through an event, not a call. `static_check.py` enforces these directions. `Runtime/Pipeline/Pass/` groups the pass classes by domain: Geometry, Lighting, Shadow, ScreenSpace, Volumetric, Translucent, Temporal, Post, Output, Debug. Volume components live in `Runtime/Volume/<domain>/` under `InfinityTech.Rendering.Volume`. The atmosphere profile lives in `Runtime/Atmosphere/` under `InfinityTech.Rendering.Atmosphere` and is not a Volume component. `AtmosphereParameter`, `AtmosphereSharedCache` and `AtmosphereViewCache` live beside it and stay in `InfinityTech.Rendering.Pipeline`. Shaders use `Shaders/Library`, `Shaders/Composition`, `Shaders/Surface`, `Shaders/Utility`, `Shaders/Mesh`, `Shaders/RayTracing` and `Shaders/Pass` with the same pass domains except Output. A shader's `InfinityPipeline/` name does not follow its file path.

### Scene world

`SceneWorld` (`Runtime/Scene/World/`, namespace `InfinityTech.Rendering.SceneModules`) is the pipeline's derived view of the scene: one module per scene type. The namespace is not `Scene` or `SceneWorld`: inside `InfinityTech.Rendering` those simple names hide `UnityEngine.SceneManagement.Scene` and the `SceneWorld` type. Each module has a persistent layer derived from that type's component registry, a view layer rebuilt per camera and, where it draws, a graph layer reset with each graph.

| Module | Persistent layer | View layer |
|---|---|---|
| `meshes` (`MeshWorld`) | entities, elements, pass caches, GPU columns | the camera's mesh culling context, views and draw lists (§7) |
| `lights` (`LightModule`) | light table by light entity id, cookie atlas, cached local shadow atlas | `LightContext`, rebuilt from the camera's visible lights |
| `probes` (`ProbeModule`) | probe table by `ReflectionProbe` entity id, probe atlas | `ReflectionContext`, two-stage admitted and priority-sorted probes |
| `skyLights` (`SkyLightModule`) | sky-light table by `SkyLight` entity id | resolved active `SkyLightState` (higher `priority` first, then lower `entityId`) |
| `decals` (`DecalModule`) | decal table, the clustered decal texture arrays | the DBuffer feature request |
| `wind` (`WindModule`) | wind zone table by `WindZone` entity id; this frame's wind and the last committed frame's | none: the wind is scene state, the same for every camera |
| `terrains` (`TerrainModule`, in development) | terrain table | per-camera section LOD for a component that has a live sector and TerrainData; no pass draws it yet |

- A component registers itself, once per enable and without a closure, in its type's `ComponentRegistry` (`Runtime/Core/`). That registry is the single authority for which components exist. It lives as long as the process, like the Unity objects it mirrors, and holds no work aimed at any world. Mesh components additionally queue their registration epochs, removals (each naming the world that holds the entity), syncs and static poses on `MeshComponent`; the world that consumes a removal applies it only when it holds the entity.
- A module table is a `SceneTable` (`Runtime/Core/`): a rebuild is staged when its registry's version changed since the published table. `SceneWorld.Update` is one transaction: every table stages, the mesh world applies the structural edits in its own transaction, and only then do the tables publish and advance their revision. A failure rolls every module back and keeps the queued work. A new world rebuilds every module from the registries, so a replaced pipeline loses no light, probe, decal or terrain.
- Spatial geometry, bounds, projection, Z-binning/tile-mask primitives (`SpatialZBinTile`), and priority-preserving 3D frustum clusters (`SpatialClusterIndex`) live in `Runtime/Spatial/` and `Shaders/Library/Spatial/` below lighting, reflection, mesh and pipeline layers; `static_check layering` enforces it.

## 3. Configuration

| Concern | Owner |
|---|---|
| Runtime compute shaders, blit material, noise textures, RT shaders | `InfinityRenderPipelineGlobalSettings` containers (`InfinityRenderPipelineRayTracingShaders`, `[ResourcePath]`) |
| Default Volume profile | `InfinityDefaultVolumeProfileSettings` on Global Settings |
| Quality Volume profile, render scale, depth-stencil format, rendering layers, shadows, atmosphere, diffusion profiles, output mode, frame settings, mesh backend | `InfinityRenderPipelineAsset` |
| Per-camera Volume mask and trigger, super-resolution override, frame-setting overrides | `InfinityAdditionalCameraData` |
| Analytic light shape and Infinity-only light fields | `InfinityAdditionalLightData` |
| Physical light color, intensity, temperature, range, spot angles, shadows, cookie, culling mask, rendering-layer mask, bake type | Unity `Light` |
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
- A Volume feature exposes `quality` plus its low-level parameters; `Resolve()` returns `F<Feature>Settings`. Atmosphere, deferred shading and temporal anti-aliasing are not Volume features.
- Runtime resources live only in Global Settings `IRenderPipelineResources` containers with `[ResourcePath]`. The pipeline asset never references runtime shaders; its material fields are optional overrides for objects created from the GameObject menu. A missing required resource fails at record or setup. `ResolveDefaultVolumeProfile` throws when the Global Settings slot is empty. There is no `Resources.Load`. Capture diagnostics shaders live in the optional `InfinityRenderPipelineCaptureShaders` container (pipeline construction requires the other three; Unity does not add a container type to an existing asset, so the Wizard's Global settings Fix adds it explicitly, marked dirty and not saved); `CaptureShadersStripper` removes it from players built without Development, and a capture request then fails while the pipeline runs. Player shader stripping lives in `Editor/Material/`.
- Debug state is runtime and owned by `InfinityDebugDisplaySettings`; `debugView` is not serialized on the pipeline asset. A debugger control exists only with a consumer.
- The pipeline reads its asset only through `InfinityRenderPipelineAsset.Settings`, one snapshot taken at construction and normalized once (clamps, cascade ratios, resolved shadow filter, and `PipelineConfigurationResolver.Evaluate` producing `EffectivePipelineConfiguration` from `DeviceCapabilitySnapshot`, with per-field statuses surfaced in the Inspector and Rendering Debugger). The opaque color formats are fixed (§8); the authored depth-stencil format falls back to the other stencil format with a platform-override status. A device without a required color format or any stencil depth format, or more than 15 diffusion profiles, is a blocking conflict: the pipeline constructor throws `NotSupportedException` with its reason and the shader stripper reports it. An Inspector edit recreates the pipeline through `RenderPipelineAsset.OnValidate`. Runtime code never writes the asset; Editor tools edit it through `SerializedProperty`.

## 4. Camera frame

`Render(ScriptableRenderContext, List<Camera>)` is the frame entry; `RenderCamera` runs one camera in four stages. `PrepareCamera` returns a `CameraSetup` holding every decision that does not need culling: render policy, frame settings, `TemporalFrameRequirements` (`Runtime/Temporal/`), dimensions, history reset, the volume update and its `VolumeSnapshot`, the validated `AtmosphereParameter`, camera uniforms, debug view, output transform, and the requested features with their support context. `CullCamera` runs Unity camera setup and culling, the mesh culling context, the terrain module's view layer, `LightContext.Build`, atlas resolution, and `ReflectionContext.Build` (`ProbeModule`), and returns `SceneCullingResults`: Unity's culling results, the main mesh culling context, the light module's view layer, the reflection module's view layer, the mesh world and the published decal count. The derived pipeline's `RecordCamera(in ViewContext, CommandBuffer)` records its pass list (the desktop list is below) from the `ViewContext` built from the frame context and both stages; the command buffer takes constants uploaded ahead of the graph. The base then runs `EnsureRequiredProducers` with the capabilities' required producers, and the render context's graph executes the recording. `EPipelineProfileId.RecordRG` and `ExecuteRG` are profiler labels around the last two stages.

`FrameFeatureSet.ResolveFrame` runs inside `PrepareCamera` on `FrameFeatureInputs` (the pipeline's required producers, frame settings, temporal resolve, `Motion`/`HiZ` requests from `CameraRenderPolicy` or active debug/capture demands, volumes, decal count, and the support context with the pipeline's feature mask and RTAO readiness). `CameraRenderPolicy` also gates shadows, physical atmosphere (`physicalAtmosphere = renderClass != ECameraRenderClass.Preview`), full post-processing (`Preview` keeps lightweight `ComputeCombineLuts` + `RasterPostCombine` only) and editor overlays (`Handles` gizmos and wireframe), while `FrameSettingsUtility.Resolve` selects `AssetDefault`, `ReflectionDefault`, or `FrameSettings.PreviewDefaults` (`PreviewDefault`) from `policy.renderClass`. Preview cameras skip atmospheric LUT/aerial froxel evaluation, resolve a `PreviewEnvironmentSource` (probe cubemap, `unity_SpecCube0`, custom reflection, or studio gradient), prefilter it into `AtmosphereGGXPrefilter` / `AtmosphereSkySH`, and composite the cubemap/studio backdrop without extra surface shader variants. `ResolveContent` runs after `LightContext.Build` on `ContentFeatureInputs` and decides tile masks, moment shadows, atlas updates and contact shadows from the collected lights. `ViewContext.sceneColor` (`SceneColorKeys`) is then derived from the resolved features: the key of the opaque, fogged, resolved and display scene color.

Recording order, with the gate that skips a step:

1. **Frame constants.** `UploadLightData`, `ComputeLightCookies`, `ComputeReflectionProbes`, `ComputeCombineLuts`, `ComputeAtmosphericLUT`, `ComputeTemporalColorPyramid`. Cookies, probes and the color pyramid record only when their feature is enabled. The atmosphere lookup requires `atmosphericalProfile`.
2. **Geometry.** `MeshOcclusionPass.CullMainViews` returns the camera's `MeshMainViews`. When temporal rendering, Hi-Z, GPU indirect drawing, live instances and a valid Hi-Z history are all present, its depth view tests the previous frame's pyramid; otherwise the depth, recovery and main views are one frustum view. `RasterDepth` creates its list from the depth view. With two stages, `CreateEarlyOccluder` records `ComputeEarlyFurthestHiZ` of that depth, `CullEarlyViews` culls the main view against it and derives the remainder of the depth view from the depth and main views, and `RasterDepthRecovery` creates the remainder depth list. Optional `RasterDBuffer` when the world contains decals, then `RasterGBuffer`, `RasterMotion`; they, forward and the translucent passes create their lists from the main view they receive. Cascade and local shadow cull one light view per slice inside those passes, so the camera's occluder never reaches them. Creating a list declares its producer, and a view's first nonempty GPU list also declares the view's visibility producer. Compile places a list producer after every pass that writes its inputs and at the start of the native group that contains its first consumer, so shadow list producers run immediately before the shadow group, on the graphics queue. A view producer has no raster consumer and goes right after its inputs: a frustum or light view reads no graph-written input, so its producer is placed at the start of the graph and its visibility transient lives until its last list producer; an occluded view's producer follows what writes its inputs: this frame's early Hi-Z for the main view, the transform versions it compares for the history view. The recovery view has no producer; its list producer follows the depth and main view producers whose visibility it reads.
3. **Depth-derived work.** `ComputeHiZ`, `ComputeHalfResDownsample`, `ComputeLightTileMask` when a local light list exists, ray-traced or ground-truth occlusion, `ComputeContactShadow`.
4. **Shadows.** `CullShadowCasterSplits` (the camera's allocated cascade and local splits, sorted by light, in one Unity `CullShadowCasters` call), `RasterCascadeShadow`, `RasterLocalShadow`, `ComputeShadowMoments` when a moment filter is in use.
5. **Lighting.** Screen-space reflection and screen-space indirect diffuse (after the shadow window, before the shading that consumes them), `RasterReflections`, `RasterDeferredShading`, optional deferred-lighting capture, `RasterEmissive`, `RasterForward`, `RasterSubsurfaceScattering` (extract and scatter), `ComputeAtmosphericSkyAndFog`, optional lighting capture. Reflection and indirect-diffuse history are written by those compute passes. The lighting buffer is the opaque scene color in every configuration.
6. **Translucency.** `RasterTranslucentDepth`, volumetric cloud and its history copy, volumetric fog and its history copy, `ComputeFogComposite` when fog or clouds record (otherwise the opaque scene color is the fogged one), translucent T0, `ComputeColorPyramid`, translucent T1, translucent T2.
7. **Temporal resolve and output.** `TemporalReconstructionPass.ComputeTemporalReconstruction` dispatches the active `ITemporalExecutionBackend` (`Native`, `STP`, `FSR`, or `SGSR`; capability-gated `XeSS` and `DLSS` fall back explicitly via `FSR -> STP -> Native`), writing unified `TemporalOutputBuffer` and unsharpened `TemporalHistoryColor`; preview cameras have none. Then `RecordCameraOutput`.

Draw-list release is paired with execution. A camera exception rolls the frame state back, discards unproduced shared reservations, and preserves the first exception. Queue-accepted work is still submitted. Physical retirement runs after a successful submit and a known completion fence.

Async eligibility is a queue assignment. It is not a measurement of overlap. A graph uses the async queue only when the pipeline's capabilities allow it and the device supports it. The current Metal validation host reports no async compute support. Early occlusion recovery and late shading, subsurface, temporal resolve and post stay on the graphics queue because their inputs are the surrounding raster work.

### Contracts

- Compute kernels (index and thread-group size), compute local keywords and blit shader pass indices are resolved once into `PipelineKernels` and `BlitShaderPasses` when `InfinityRenderPipelineResources` loads, and again in the first frame after an Editor import of a shader or compute shader. `FeatureRegistry` evaluates each feature's kernels and textures at that moment; per camera it adds only the pipeline's feature mask and temporal, diffusion-profile and RTAO support. A kernel no feature gates, and every blit pass, is required: resolution throws. Passes read both tables at record time through the `InfinityRenderPipelineResources` they receive, never a stored copy, so a re-resolution reaches every pass.
- Volume, asset and dependency configuration run before culling. Recording that depends on scene content is decided after `LightContext.Build`.
- Every camera requests the pipeline's `PipelineCapabilities.requiredProducers`. Resources that cannot support one fail whenever they resolve, after a shader import included, and the base throws after recording when a camera did not produce one or active `EFrameFeature.TemporalReconstruction`. A feature outside `PipelineCapabilities.features` does not record and reports "This pipeline does not record it."; RTAO is ready only in a pipeline that records it. A camera that records motion declares `DepthTextureMode.MotionVectors` once; the pipeline does not rewrite the flag every frame.
- A pass decides whether an optional input exists from the feature set (or the producer's own allocator state, as for shadow moments) and reads it with `QueryTexture`, which throws when the producer did not register it. It never infers a producer from whether a resource happens to be registered; `TryQueryTexture` remains only for debug views and for a translucent stage that adopts the reactive mask an earlier stage created.
- Per-camera inputs reach a pass only through `ViewContext`, taken by `in` and never stored; no pipeline field holds the active camera. A pass reads the frame number, `cameraUniform.rawFrameIndex` (for per-camera temporal and noise progression even when EditMode `Time.frameCount` is frozen), `cameraUniform.deltaTime` (the realtime since this camera's last committed frame; a rolled-back frame folds into the next interval and a camera's first frame uses 1/60 s), the shadowmask mode and the light context from it, never from `Time`, `QualitySettings` or the scene world. `CameraFrameState.CommitFrame` commits extensions against `cameraUniform.rawFrameIndex`.
- Camera matrices live in the `ViewUniform` constant buffer (`Shaders/Library/ViewUniform.hlsl`, GPU-RECORD `ViewUniform`), which declares only constants some shader reads: the matrices, each under the name of its exact variant, the depth parameters (near, far, orthographic, reversed Z), the current and previous TAA jitter in sampled UV, and `View_TemporalParameters` carrying the O(1) per-camera surface texture mip bias (`ViewTemporalMipBias()`). `CameraFrameState` owns one `UniformBuffer<ViewUniform>` per camera; `CameraUniform.SetUniformData` writes it once before culling and binds it globally, so raster and compute passes, async ones included, read the same values and no pass copies a camera matrix. Compute shaders read the camera position and forward from these matrices (`ViewPositionWS`, `ViewForwardWS`) and the projection kind from the depth parameters (`ViewIsOrthographic`); no pass uploads a camera vector, depth parameter or jitter. Raster shaders read the engine's `_WorldSpaceCameraPos` from `SetupCameraProperties`. The camera's shadow constants (`ShadowUniform`, in `ShadowSampling.hlsl`) and light-loop constants (`LightLoopUniform`, in `Lighting/LightLoopUniform.hlsl`) are two more such records, each a `UniformBuffer<T>` bound under its type name and written once into the camera command buffer at the start of the desktop `RecordCamera`, after `CullCamera` built the lights; resource bindings stay with `ShadowInputs` and `LightLoopInputs`, and no pass sets a shadow or light-loop scalar. The graph joins the async queue at its end, so a later camera's upload never overtakes a reader. Shadow casters project with `_ShadowCasterViewProj`, which the shadow passes set per cascade or local face; they never touch camera constants. The UnifiedRayTracing occlusion shader receives its matrix through the backend's binding calls.
- A missing volume or a disabled optional feature skips recording; so does an optional feature whose kernel is missing, with its reason in the Rendering Debugger. A pass that records trusts the tables: it neither looks a kernel up by name nor checks it again. Lighting, active temporal anti-aliasing and display throw at record when their contract is broken. Execute never contains `if (shader == null) return`.
- History copies of previous-color effects sit after the independent raster window. A graphics transfer immediately after an async producer joins that producer.

## 5. Render graph

`RGBuilder` records the passes and resources of one camera's graph, then compiles and executes them on a `ScriptableRenderContext`. It names neither the pipeline nor a type of the mesh pipeline. Passes run in recorded order: compile only places declared passes, drops unused ones and groups the rest.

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
- The scoper belongs to the graph builder and clears with the recorded graph. A key names one producer's output for the whole graph: a producer registers only its own fixed key, and nothing moves or republishes a key (R18). A stage whose producer depends on features is read through `ViewContext.sceneColor`, derived with the same conditions those producers record under; consumers do not guess among `LightingBuffer`, `FoggedSceneColorBuffer` and `TemporalOutputBuffer`. With a linear intermediate, the debug view keeps its input under `PreDebugColorBuffer`, writes `DebugViewBuffer`, and `DisplayColorBuffer` is registered once from `sceneColor.display` as the present source.
- Feature code uses `IComputeCommands`, `IRasterCommands`, `IRaytracingCommands` and `ITransferCommands`, implemented by graph encoders. Each encoder keeps its pass type's restrictions and forwards to one `RGCommandCore` that holds the command buffer and the graph's own `RGResourceFactory`; there is no global current factory and no wrapper outside the graph. Graph handles are bound only through an encoder, which resolves them through that factory, so a handle from another graph is rejected where it is bound. While a pass executes in an Editor or checks build, the factory knows that pass and every graph handle an encoder binds must be declared by it: a texture sampled (`ReadTexture` or `WriteTexture`) or pass-local, a buffer or constants read, written or pass-local. An attachment alone declares no shader read; the failure names the pass and the resource and comes before the lifetime check. Raw `GraphicsBuffer` and `RenderTargetIdentifier` bindings, mesh submission, input-attachment binding and pass-constant uploads are outside this check. `RGTextureHandle` and `RGBufferHandle` have no implicit conversion to a Unity resource, and encoders define no `implicit operator CommandBuffer`. Encoders take shader property IDs, never names, and no `params` overloads; the unified ray-tracing acceleration structure, `SetRayTracingShaderPass` and `DispatchRays` keep a name because Unity has no ID variant. A compute keyword is set through `SetKeyword(ComputeShader, in LocalKeyword, bool)` on the encoder, not on the shader.
- A compute pass's per-graph constants are one GPU-RECORD written at record time with `WriteConstants`, which returns an `RGConstantsHandle`: the record is staged in 16-byte units and copied, when the pass begins and on that pass's queue, into a pass-local pooled constant buffer, which the encoder binds with `SetComputeConstantBufferParam`. The buffer is an ordinary pass-local graph resource, so its lifetime and queue fences are the graph's. A record mirrors its HLSL `cbuffer CBV_<Name>` field for field at the cbuffer packing offsets and fills whole 16-byte registers; the `records` static check compares the offsets. Only values that differ between dispatches of one pass execution are set per dispatch, as loose globals (`RenderGraphConstantsGpuTests` covers the record path).
- `ReadOnlyDepthStencil` is set only when the pass declared read-only depth via explicit `EDepthAccess` and does not write it. A raster pass that attaches depth read-only may sample that depth through the same handle only after declaring it with `ReadTexture`; the declaration keeps the pass out of a native group that writes that depth, so the store precedes the sample. A compute pass binds the stencil plane with `SetComputeTextureParam(..., RenderTextureSubElement.Stencil)` and decodes the loaded value with Core RP's `GetStencilValue` (§8). The camera depth-stencil format is `D24_UNorm_S8_UInt` or `D32_SFloat_S8_UInt` (`EDepthStencilFormat`); shadow atlases keep their own depth formats.
- A full-screen raster pass draws one procedural triangle: `DrawProcedural(identity, material, pass, Triangles, 3)` with the vertex position from `SV_VertexID` (`Shaders/Library/FullScreenTriangle.hlsl`). `IRasterCommands` has no mesh draw and the package has no full-screen mesh. A color-only target uses the color-only `SetRenderTarget` overload; an empty depth identifier is never put in a `RenderTargetBinding`. Attachment Load is a read. Depth that a later effect or capture consumes is stored.
- A pass is named by its `ProfilingSampler`. `ProfilingSampler.Get` returns null in non-development players, which have no profiler: such a pass records and executes the same without a name, and a null sampler opens and closes no profiling scope.
- `CommandBufferPool.Get()` is unnamed. Camera and pass groups use `ProfilingScope(cmd, sampler)`. A `ProfilingSampler` name never matches a `cmd.BeginSample(string)` argument. In-pass markers use a cached `ProfilingSampler` of that name (`BloomDownsample`, `BloomUpsample`, `MeshViewOcclusion`, `WriteDrawList`). `ProfilingScope(sampler)` without a command buffer is a CPU-only track.
- CPU time has three owners and does not reuse a pass `ProfilingSampler`. The pass sampler, including `CustomSamplerId`, is the GPU and execute name. The pipeline owns `Record.<method>` around each call inside `RecordCamera` and around the base's required-producer check, and `ProcessLight.<stage>` around shadow-cache configuration, cookie resolution, probe resolution, content features and the camera command execution. Lighting owns `Light.<stage>` and `Shadow.<stage>`. Mesh owns `UpdateMeshWorldGPU` and `Mesh.<stage>`. The render graph owns `RG.Compile.<stage>` and `RG.Execute.<stage>`, and those names do not mention a pipeline or a mesh. Each table is `static readonly ProfilerMarker` fields on that layer. `Begin` and `End` do no work in a non-development player, and none of these markers is written into a command buffer.
- RAW, WAR and WAW hazards compile on the effective queue, gated by device async-compute and fence support. An async-queue fence is never queried as a CPU completion signal on a Metal device that does not support it.
- Native submit, queueing the final fence and accepting the frame transaction are three results. A fence that was never queued acknowledges no work.

## 6. Resources and history

`ResourcePool` owns physical textures and buffers for the graph and for other clients; nothing else in GPUResource or RenderGraph allocates GPU memory. Every acquisition returns a handle carrying its lease (acquisition generation), and a return through a handle of an earlier acquisition throws. The pipeline requires graphics fences at construction. `BeginFrame` opens a recording epoch. Release keeps recording references and queued GPU use; the release overloads without a reuse fence rely on that tracking alone. Same-queue reuse follows queue order. Opposite-queue reuse waits on a queued dependency. CPU `SetData` requires no recording or pending use and a CPU-queryable completion, or a separate writable allocation. A CPU frame transition is not permission to write.

Retention watermarks are 400 MiB for textures and 64 MiB for buffers. Resources idle for more than two successful submission epochs are evicted oldest first above those watermarks. The watermarks are not a working-set limit. Destruction waits for a CPU-queryable completion fence and does not block the CPU. Size counters are format estimates, not driver residency.

`HistoryCache` is the only image-history store. It borrows its committed and pending targets from `ResourcePool` and returns replaced or discarded ones with the frame's reuse fence; its owner disposes it before the pool. Readers import the accepted history through `HistoryCache.Read(id, descriptor, resetHistory)`, the one validity rule: same logical layout, committed at least once, not discarded by the camera's reset; a feature that can skip frames also requires its accepted flag. Writers import a pending target with the same descriptor. A producer writes the pending target directly. Pending history is accepted only after the camera submission succeeds. A failed camera or a failed frame resets history. Every owner of speculative GPU state is an `IFrameTransaction`: the atmosphere shared cache, shading lookup tables, local shadow cache, cookie atlas, reflection probe atlas, decal texture arrays and scene wind are registered once on the render context; each camera's history cache, atmosphere view cache, combine LUT cache and typed feature state extensions (`ICameraStateExtension`, registered via `CameraExtensionKey<T>` on `CameraExtensionRegistry` — covering screen space, lighting, atmosphere, mesh motion and temporal backend state) are owned by its `CameraFrameState`. `Render` drives them in one order: `BeginFrame`, `CameraFailed(queueUncertain)` for a throwing camera, `CommitFrame` or `RollbackPending` by the frame's submission, `FlushRetired` with the reuse fence. Each owner states its own camera-failure policy: camera-owned caches discard all pending writes, the shared atmosphere cache drops unproduced pending targets, in-place atlases keep pending state after a queue failure so completion invalidates it, and the local shadow cache relies on commit to invalidate unqueued tiles. Committed and pending acquisitions swap with their descriptors. A failed pending resize does not replace committed history.

Logical width and height are the pixel coordinates and the dispatch bounds. Allocation width and height are the physical compatibility key. `TextureDescriptor.Equals` compares the full logical descriptor. Physical compatibility is a separate field-level compare. History is not rebuilt through `RenderTextureDescriptor`, because that conversion drops the depth-stencil format and the mip count.

Each camera has its own `TextureCapacityState` for internal and display extents. Capacity aligns to 64 texels, grows by at least 12.5% when exceeded, and shrinks after 30 accepted requests whose three-request peak is below 75% of the capacity area. Orientation changes reset that history. Failed submissions do not advance it. A capacity-only change does not invalidate history. Preview and capture cameras do not grow another view. Fixed lookup tables, atlases and external targets use exact allocation.

Screen-texture bindings carry logical and physical metadata. Binding a graph texture to a property in the generated view registry writes that texture's descriptor view, mip-scaled for a mip binding, to the property's `_InfinityView` companion; a graph texture without a logical size is rejected there. A texture outside the graph has no descriptor, so the encoder rejects it for a registered property unless the caller states its view with `TextureView.Whole` or an explicit `TextureView`. Normalized sampling uses `TextureView.hlsl`. Integer loads use logical pixels. Material texture sampling is unchanged. Binding registries are generated with `python3 -B Tools/TextureViews.py --write`.

`MeshWorldGPU.transformVersions` is the exception to image-history ownership. It holds immutable matrix and generation buffers per entity slot. A camera keeps accepted and pending version references. A revision advances only when matrices or slot membership change. Dirty 64-slot pages upload once per version, and a compute producer copies the unchanged elements. Shader motion checks world identity, snapshot range and slot generation.

Clear depth and sampled depth are different values. `ClearRenderTarget` and `AttachmentDescriptor.clearDepth` take `GraphicsConventions.ClearDepthFar`, which is normalized so that 1 means the far plane. Shader comparisons against a sampled depth buffer use `GraphicsConventions.SampledFarDepth`.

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
| `staticGridRevision` | a static entity is created, removed or re-posed; its `Visible` flag or a mask changes; it gains its first or loses its last element set | cell grid, `ShadowCasterBounds` |
| `dynamicGridRevision` | the same facts of a dynamic entity, and a change of its `MeshEntityBounds` | cell grid, `ShadowCasterBounds` |
| `transformRevision` | any pose or world box changes; an entity is created or removed. Never without a transform-dirty slot, so a change of mobility alone does not advance it | transform versions (§6), ray tracing |
| `structuralRevision` | an entity is created or removed; its flags, masks or element set change; a material's state changes | ray tracing |

- A change of mobility advances both grid revisions. Dynamic motion never advances the static one, so the static cells and the static half of every caster query survive it.
- The grid build and the culling jobs read the entity tables on workers. Whoever writes those tables calls `MeshEntityGrid.Complete` first. Culling depends on the build as a job; during recording only `ShadowCasterBounds` waits for it on the main thread.

### Pass

The pass table is pipeline data (R1): `PipelineCapabilities.meshPasses` reaches the world at construction, and a `MeshPassId` is an index into it. The mesh code never names a pass; the desktop table is `InfinityMeshPasses`. Lighting learns which entry holds the casters from `PipelineCapabilities.shadowCasterPass`.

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
- `TranslucentColor` passes always sort strictly back to front on the CPU backend; ray tracing reads LOD 0 sections independently of per-view LOD culling.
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
- `EnvironmentIrradiance` is the surface's baked source, else the sky. A dynamic GI source replaces that one function.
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
- A program includes exactly one shading model, before `SurfaceData` and `LightIntegration`; the light loop and the pass cores call only the model's fixed functions. The environment BRDF has one authority, the DFG table; no shader evaluates an analytic environment BRDF approximation.
- The material schema, the generated `UnityPerMaterial` layout and the snapshots come from one compiler revision; a compiler change bumps `ShaderCompositionCompiler.Version` and regenerates the snapshots. Editor load and reimport compile in memory and never write a source asset.
- Metal value and out helpers initialize their results before guarded work and return once where the cross-compiler requires a single exit. Resource access stays behind its validity gate. A rejected surface keeps its raw depth. Ray loops exit through an explicit found state and `break` without changing traversal order. Diagnostics are not suppressed and a callee result is not replaced with a caller-side default. Kernel bounds exits and group-barrier participation keep their meaning.
- A degenerate normalization is guarded before a reciprocal length. Required resources are bound and physical inputs validated at setup; no fallback texture substitutes. Compute passes take kernel index and thread-group size from `PipelineKernels` and derive dispatch group counts from that size. Deferred shading is a three-vertex raster draw. The clustered light lookup keeps 16×16 tiles.
- Shader warning acceptance is public `ShaderUtil` diagnostics after a production dispatch or draw, a fresh log window and the current Example feature chain. A fixture, a reimport or `FindKernel` alone is not that acceptance.

## 9. Lights

Lights, reflection probes and decals follow one pattern: a module of the scene world (§2) holds the table and the atlas, and a context (`LightContext`, `ReflectionContext`, `DecalContext`) is rebuilt for each camera from what it sees. Authoring is in the Manual ([Lights](Docs~/Manual/lights.md), [Decals](Docs~/Manual/decals.md), [Reflection probes](Docs~/Manual/reflection-probes.md)).

### Light shape

A light's shape is the `LightSourceShape` of its enabled `InfinityAdditionalLightData` once that is authored: by adding the component in the Editor, by an edit or by `SetShape`. Otherwise it is derived from the native `Light`.

- Unity keeps the native area size and sun angle only in the Editor, so a player cannot derive them. `LightShapeBuildProcessor` freezes the derived shape of every light in each scene a player build processes, in the built copy only. A light that a player renders without one, such as a spawned prefab that was never authored, has its type's default extent.
- `Light.intensity` is stored in the canonical unit of its shape: Lux for directional and box lights, Nits for rectangles and disks (a disk cone included), Candela for the rest. `LightIntensityUtility` converts at the edges, in the inspector and the IES importer; record packing and the lightmapper read the stored value.
- `LightRecord` has no shape enum. A shape is the combination of its parameters and `LightRecordFlags`, which mirror the `LIGHT_FLAG_*` defines of `LightRecord.hlsl`.

### Light list

`LightContext.Build` sorts the visible local lights by view depth and writes logarithmic depth bins on the CPU; `ComputeLightTileMask` writes the screen-tile masks on the GPU. `LightLoop.hlsl` intersects the two for every reader: deferred, forward and translucent shading, contact shadows, volumetric fog and clouds, and the lighting debug view. The tiles are not culled by opaque depth, because translucent surfaces and volumes read the same list.

### Reflection

Two paths fill the specular environment. They share `ReflectionProbeRecord`, whose influence and projection only `ReflectionRecordPack` builds and `ReflectionProjection.hlsl` evaluates, and the prefiltered probe atlas, so influence, fade, projection and roughness mapping agree.

| | Clustered probes | Raster reflection volumes |
|---|---|---|
| Source | Unity `ReflectionProbe` | `InfinityRasterReflectionVolume`: its own mesh, cube and material |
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

- Unity `Light` owns color, emission unit, intensity, temperature, range, spot angles, shadow enable (`Cast Shadows`), strength, bias, near plane, culling mask, rendering layers, bake type, bounce intensity and the cookie. `InfinityAdditionalLightData` owns `LightSourceShape`, intensity edit mode (`m_IntensityEditMode`), and the Infinity-only fields: shadow filter, update mode, contact shadow, volumetric weights, IES, distance fade and light layer. Derived native fields (`type`, `shapeRadius`, and in the Editor `areaSize` and `shadowAngle`) are written on user edits and API setters, never on load. Each visible light's `InfinityAdditionalLightData` is read once per camera from the light module's table into `LightContext.AdditionalData`, and each visible probe's `InfinityAdditionalReflectionProbeData` from the probe module's table; record packing, cookies, probes and shadow caching read them there and never call `TryGetComponent`.
- Atmosphere and light-list outputs are consumer inputs; producers do not prebind them as globals. Every light-list consumer declares the z-bin and tile-mask buffers and binds them with `LightLoopInputs` (`LightLoopUniform`); reflection consumers bind `ReflectionInputs` (`ReflectionUniform`) independently. The cookie atlas and reflection probe atlas are declared and sampled only under `INFINITY_LIGHT_COOKIES` and `INFINITY_REFLECTION_PROBES` from whether the camera produced each atlas, with no stand-in texture (`InfinityShaderStripper` keeps both variants). Light-context and reflection-context uploads are Transfer producers; replaced buffers retire after submit.

## 10. Shadows

Cascade shadows use four splits in a 2×2 atlas. The asset owns resolution, split ratios, blend width and shadow distance. Local shadows use a shared power-of-two quadtree atlas (`ShadowAtlasLayout`) sized by `ShadowAllocator.ResolveLocalAtlasSize` from the asset's width (`localShadowMapResolution`) and height (`localShadowMapHeight`, 0 keeps the atlas square), each a power of two. Tile tiers and the cube cap follow the shorter side, so a 2:1 atlas holds twice the tiles of its square side at the same tiers; atlas UVs and `_LocalShadowMapSize` carry each dimension, and the cached atlas keeps the frame atlas height. `ShadowResolutionHistory`, keyed by light and camera, selects each light's desired tier (`[minTile, maxTile]`, 6-face cubes capped at a quarter of the shorter side) from screen-space projected pixels of `ShadowAllocator.ProjectedExtent` (for a cone or pyramid spot the tile's half width on a reference plane at `range · cos(min(half angle, 45°))`, so cones wider than 90° grow with `tan` like their projection) with hysteresis (`1.25×` upgrade / `0.75×` downgrade) and a `0.25 s` cooldown on `FrameContext.realtime`, and records the tier each allocation assigned, tagged with that allocation's serial: a light holding a tile from this camera's previous allocation ranks `1.25×` higher, and for `0.25 s` after its assigned tier changes it may not exceed that tier (downgrades apply at once). A local light's shadow distance is `InfinityAdditionalLightData.shadowDistance` when positive, otherwise the asset's `shadowDistance` (`ResolveShadowDistance`); culling uses the larger of the asset's distance and the longest enabled local one (`ResolveLongestShadowDistance`, rebuilt after an enable, disable, edit or shape change; non-positive or non-finite values follow the asset). A local light is a candidate while its nearest point (distance minus range) is inside its distance; its fade falls from 1 at `0.9 ×` the distance to 0 at the distance, scales its score, and is stored in `LightRecord.misc.y`. `MixBakedAndRealtimeShadow` joins it with the receiver's view-depth fade against the same distance (`misc.w`; the asset's for a directional light) into one fade of the realtime shadow toward baked visibility (only Mixed directional lights read a shadowmask), so no receiver keeps a shadow past the culling distance; volumetric fog and clouds fade the realtime shadow by `misc.y`. Candidates are scored by luminance-weighted strength over distance (single-tile shapes win ties), all admitted at `minTile` in score order up to `maxShadowedLocalLights` (`1–128`) and the atlas area, then upgraded in the same order to the largest power-of-two tier up to their desired one that still fits, and packed descending by assigned resolution for zero fragmentation. A packed light below its desired tier counts as downgraded; a candidate without a tile counts as dropped. Shadow filters compare their taps across the receiver plane of the geometric facet (`FacetNormalWS` in `Common.hlsl`), never the normal-mapped shading normal: forward and translucent passes take it from the screen derivatives of the position, deferred shading from the four depth neighbours (each axis uses the neighbour closer in eye depth, `ScreenSpaceAxisTangent`), falling back to the interpolated or GBuffer normal where the facet is degenerate. A spot, rectangle or disk uses one tile; a point, sphere, line or tube uses six cube faces. `SpotBox` is orthographic; rectangle and disk tiles cover a 120° cone from behind the emitter (`apexOffset`), and `DiskCone` traces from its rim apex. Local casters are culled against the culling shadow distance.

`LocalShadowSliceGPU` (96 bytes) projects emitter axes (`emitterAxisU`, `emitterAxisV`), `texelScaleY`, shape mode (`PCSS_SHAPE_DISK`, `PCSS_SHAPE_RECT`, `PCSS_SHAPE_CAPSULE`), and `apexOffset` (`momentParams.y`). `SampleShadowPCSS` in `ShadowSampling.hlsl` performs shape-aware anisotropic blocker search and filtering (Roberts R2 oriented box for `Rect`, projected segment + transverse disk for `Line`/`Tube`), uses an emitter-plane depth baseline (`depth - apexOffset`) for planar slices so near-emitter occluders keep full penumbra scale, and clamps taps to integer `[tileMin, tileMax]` texel bounds to prevent cross-tile bleed.

`EShadowFilter` is Hard, PCF, PCSS, VSM or EVSM, per light (`InfinityAdditionalLightData.shadowFilter` is the sole authority; bare lights without the component default to PCF, while native `Light.shadows != LightShadows.None` controls only shadow casting enable). PCSS requires `LightShapeUtility.HasPCSSSize`; zero-size emitters fall back to PCF and show guidance in the Light inspector. `InfinityRenderPipelineAsset.Settings.shadowFilter` holds the quality preset or the custom filter settings. VSM and EVSM build a half-resolution moment atlas for the slices that use them. The keywords `INFINITY_CASCADE_SHADOW_MOMENTS` and `INFINITY_LOCAL_SHADOW_MOMENTS` compile that sample only when the camera produced the atlas, and the pass binds that atlas. Volumetric fog and clouds sample shadows via `SampleCascadeShadowVolumetric` / `SampleLocalShadowVolumetric`: VSM / EVSM lights read the 1-tap moment atlas, while Hard / PCF / PCSS lights take a single tile-clamped `GatherRed` 2×2 bilinear depth comparison.

`EShadowUpdateMode` is EveryFrame, OnEnable or OnDemand. Directional lights update every frame. `LocalShadowCache` uses `ShadowAtlasLayout` for variable power-of-two cache slots matching each light's frame tile resolution, atomically acquires or rolls back multi-face cube groups (`ReleasePendingGroup`), relocates and invalidates when resolution changes (`RelocatedThisFrame`), pre-resolves `OnEnable` casters onto cache slots, protects degraded `OnDemand` slots via `skipCacheSave`, evicts removed lights (`LocalShadowCache.EvictLight`) and LRU slots with buddy coalescing (`EvictedThisFrame`), and advances OnDemand versions through `RequestShadowMapRendering`. Cached tiles hold static casters as of their last render; there is no dynamic-caster overlay.

Contact shadows trace the sun as one long ray and up to 24 local lights, largest on screen first, as short rays. Other directional lights are not included. The Volume owns the step counts. Volumetrics do not consume contact shadows.

Mixed lighting supports baked indirect and shadowmask. Baked visibility belongs to Mixed + Shadowmask directional lights only: `LightContext.Build` gives the first two visible ones slots 0 and 1 (`LightRecord.bakedVisibilitySlot`; `_MixedLightChannels` maps a slot to its Unity shadowmask channel, −1 when empty). The geometry draw stores their visibility in the sideband's G and B; forward shading selects the same two values from the renderer's own shadowmask. A third such light is counted (`lastDroppedMixedLightCount` in the Rendering Debugger, a warning in the Light inspector) and has realtime shadows only. Local lights never read the shadowmask: a Mixed local light has realtime shadows and baked indirect. Distance shadowmask is the Quality shadowmask mode. Subtractive mixed lighting is not supported. Visible `Light.bakingOutput` decides shadowmask for native lights (`LightContext.MixedLightChannel`). Mesh state is not that authority.

Analytic shadow and indirect occlusion (`Runtime/AnalyticShadow/`, `AnalyticShadowModule` on `SceneWorld`, `AnalyticShadowPass`) complement shadow maps, contact shadows and screen-space AO using `InfinityAnalyticOccluder` primitives (`Sphere`, `Ellipsoid`, `Capsule`, `Box` over `SpatialVolume`) filtered by `ERenderingLayer`. `AnalyticShadowContext` builds two separate 3D `SpatialClusterIndex` instances (64×64 tiles × 16 logarithmic Z slices, bound via `AnalyticShadowUniform` 48 B and `AnalyticOccluderRecord` 112 B): an indirect cluster index from `ComputeIndirectInfluenceBounds` (`indirectFalloffDistance`) and a direct shadow cluster index from light-extruded `ComputeDirectShadowBounds` (`directMaxDistance` and penumbra cone across active directional and local lights), strictly keeping Geometry Bounds, Indirect Influence Bounds and Direct Shadow Influence Bounds distinct. `AnalyticShadow.hlsl` shares `SpatialGeometry.hlsl` primitives and runs in deferred, forward and translucent shading under `INFINITY_ANALYTIC_SHADOW`: indirect occlusion multiplies indirect diffuse and environment specular alongside AO, never emission or direct light, while direct cone shadow attenuates per-light visibility without merging into AO.

### Contracts

- Cached depth-atlas tile copies stay raster: Unity `CopyTexture` forbids a partial depth-only copy.
- `ShadowCasterBounds` addresses a slot by light id and scene mask. A slot that was not queried for more than one frame is dropped. The live slot count stays within the queried lights times the scene masks used. A hit on the static half requires `staticGridRevision`, a hit on the dynamic half `dynamicGridRevision`, and both require the shadow pass revision and the light's own masks and pose. The returned bounds are the union of the two halves; a local query asks the dynamic half only when the static half has no caster.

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

One producer owns `OcclusionBuffer` in a frame. Ray-traced occlusion takes it when the pipeline records it, the asset, the Frame Settings and its Volume enable it, and the Unified Ray Tracing environment is ready with at least one instance; the first condition that fails is shown in the Rendering Debugger. Otherwise ground-truth occlusion takes it on a camera with temporal reconstruction, when the Frame Settings and its own Volume enable it. Unified Ray Tracing uses its hardware backend where the device supports one and its compute backend elsewhere, Metal included. Both producers share `AmbientOcclusionDenoise`.

### Subsurface scattering

`RasterSubsurfaceScattering` records after forward shading, the last writer of a skin pixel's color and diffuse share R (§8). Two full-screen draws, admitted by stencil bit 2, extract `D = C · R` and blend `t · blur(D) + C · (1 − t · R)` over Scene Color, with t the profile's thickness, so exactly what was blurred is removed. R is a luminance share, so `D` also holds that share of the pixel's specular and emission (§16). A pixel whose profile is missing keeps its color.

The Volume owns the enable flag and the sample count; the pipeline asset owns the profiles, at most 15. `ShadingLookupTables` uploads them whenever one exists, because pre-integrated skin reads them without this pass.

### Contracts

- Screen-space reflection `Samples` is rays per pixel, 1 to 4; `ResolveSamples` is the Poisson reuse count, not a ray count. There is no world-space ray length. Hit color is the accepted unsharpened previous frame. SSR temporal hysteresis for reconstruction variance stays 0.5.
- Only `_SUBSURFACE_SCREENSPACE` materials scatter, and they are Forward opaque. Profiles are 1..15 in the sideband; the material stores 0..14.
- Ray-traced occlusion selects `ComputeRayTracedOcclusion` or `RayTracingOcclusion` from its Unified Ray Tracing backend; its graph pass type stays RayTracing. Unity imports `VisibilityRTAO.urtshader` as compute and ray tracing subassets. Its `only_renderers` directive uses Unity 6.6's `dx12`, `vulkan`, and `metal` compiler identifiers.

## 12. Atmosphere, fog, clouds and translucency

`AtmosphericalProfile` on the pipeline asset is the only physical atmosphere configuration. `AtmosphereParameter.FromProfile(null)` throws. `ThrowIfInvalid` rejects out-of-range thickness, scattering, heights, ozone and sun angle. Lengths are meters. Scattering and absorption are stored per kilometer and multiplied by `ScatterPerKmToPerMeter` (0.001) at bind. Volume does not override the atmosphere, and there is no `AtmosphereParameter.Default()`. The atmosphere's sun is the camera's sun record; a camera without a directional light has no sun, its sun radiance is zero and the sky and its irradiance are black.

Scene-level dynamic sky IBL is authored independently on `SkyLight` (`SkyLightModule`, `ESkyLightSource { Atmosphere, Cubemap }`, higher `priority` first, then lower `entityId`) without modifying physical atmosphere scattering or adding surface shader variants: `ViewUniform` stores offset-from-identity diffuse/specular modulation (`View_SkyLightDiffuse`, `View_SkyLightSpecular`, yaw rotation `RotateSkyDirection`). `Atmosphere` mode retains physical SH and GGX LUTs while `Cubemap` mode prefilters the active cubemap into `AtmosphereSharedCache`'s custom-sky slot (`CustomSkyIBLKey`) (`CubeFilterUtility`, SH projection/reduction) and optionally overrides the sky background (`overrideSkyBackground`) while preserving `enableAerialPerspective` fog over foreground geometry.

Lookup tables and the aerial-perspective volume are compute products. Cubemap faces are a `RWTexture2DArray` (`atmosphereCubemapHandle` dedicated to `AtmosphericSkyFogPass`). Sky and fog are applied in `ComputeAtmosphericSkyAndFog` after opaque lighting and before translucent depth.

Volumetric fog and volumetric clouds record when their frame setting is on, the Volume component is active, and their kernels exist. Fog builds an 8×8-pixel froxel volume and reads the light loop. Clouds trace at half internal resolution, require the atmosphere transmittance table, and read the light loop and shadow inputs. Both sample shadows through the O(1) volumetric shadow path (`SampleCascadeShadowVolumetric` / `SampleLocalShadowVolumetric`) instead of surface multi-tap PCF / PCSS loops. Each keeps its own history.

Translucent depth is followed by clouds, fog, fog composite, T0, the color pyramid, T1 and T2. T1 is the refraction stage and reads the pyramid. T0 is lit before that pyramid. T2 is the last translucent stage and includes unlit and overlay-canvas geometry that is not the screen-space overlay list. Lit translucent stages shade with the forward opaque model (`TranslucentShading.hlsl`, `ShadeTranslucent`) from their per-object baked data, without the opaque screen-space signals, and write premultiplied color under `Blend One OneMinusSrcAlpha`: `rgb = coverage · (specular + emission + (1 − T) · diffuse + T · interface · refracted · baseColor)`, `a = coverage`. Coverage is how much of the pixel the surface covers; the transmittance T is how much of its diffuse the scene seen through it replaces, with `interface` the base lobe's transmitted share. T0 and T2 have no pyramid, so the scene shows through the blend untinted, `a = coverage · (1 − T · interface)`. `TranslucentPass` requests lightmaps, light probes, occlusion probes, shadowmask and light-probe proxy volumes per object.

### Contracts

- The atmosphere compute shader uses one unit system, meters with scattering converted at bind; not both. Atmosphere tables are not produced with `Blit`, `SetRenderTarget` or `BuiltinRenderTextureType`.
- The per-camera view cache (sky-view table, aerial-perspective volume, sun buffer) keys on the atmosphere parameters, the sun direction and illuminance, the camera position quantized to 1 m and the exact unjittered view direction and projection. The aerial-perspective volume is aligned to the frustum, so turning in place regenerates it.
- Atlases that live across cameras and frames follow `AtmosphereSharedCache`: pending reservations, production marked by the queue observer of the recording pass (`MarkRecordedProduced` for the probe, cookie and decal atlases), unproduced reservations returned by `CameraFailed`, commit with the submitted frame, physical retirement after submit. Cross-frame keys are instance IDs, not per-frame record indices.

## 13. Temporal resolve and output

`UNITY_MATRIX_VP` is `Matrix_ViewJitterProj`. Depth and GBuffer are rasterized in jittered clip space. Reconstruction from a depth buffer uses the jittered inverse view-projection. A `Matrix_*FlipY*` in this package means `GL.GetGPUProjectionMatrix` with `renderIntoTexture = false`. Motion vectors use the jittered position for coverage and the unjittered clip positions for velocity.

Temporal reconstruction (`TemporalReconstructionPass`) executes through a single RHI backend table (`ITemporalExecutionBackend` indexed by `ETemporalBackend`):

- `Native`: unifies `NativeAA` and `Upscaling` (`TAA_UPSCALING` local keyword) in `Compute_TemporalAntiAliasing.compute` with 3×3 closest-depth motion dilation, jitter-aware sub-pixel Gaussian reconstruction, bicubic YCoCg history with reversible luminance compression, linear-RGB accumulation, 8×8 + 1px halo LDS display-only sharpening, and `MainDebug` diagnostics.
- `STP` uses Core RP 17.6.0 setup, pre-TAA and `StpTaaF` already supplied by the installed Unity package. The InfinityRP dispatches use the camera's three committed projections and views, with ceil-divided convergence for partial tiles. STP stores its encoded feedback and intermediate color in `A2B10G10R10_UNormPack32`. `StpTaaF` emits the public HDR result independently of that feedback.
- `FSR` uses the AMD FidelityFX SDK v2.4.0 FSR 3.1.6 Upscaler shader sources in `Shaders/Pass/Temporal/FidelityFX`, with `NativeAA` and `Upscaling` modes. The integration preserves prepare inputs, luminance and shading-change pyramids, reactivity, luminance instability, accumulation and optional RCAS. The luma tail runs after a graph dependency on the tile output. Reconstructed depth uses atomic operations on a structured buffer. InfinityRP passes identity exposure because its exposure runs after TRC. The public `B10G11R11_UFloatPack32` history is the unsharpened color. AMD's lock is a separate `R16_SFloat`. [AMD FidelityFX SDK v2.4.0](https://github.com/GPUOpen-LibrariesAndSDKs/FidelityFX-SDK/releases/tag/v2.4.0)
- `SGSR` uses Qualcomm's Unity v1.0.0 SGSR v2 Convert, Activate and Upscale path with the reference nine-tap filter. It keeps signed reactive feedback in private history. The camera adapter supplies jitter-free motion in the reference direction and actual projection depth. SGSR supports `Upscaling`. [Qualcomm SGSR for Unity v1.0.0](https://github.com/SnapdragonGameStudios/com.qualcomm.snapdragon.sgsr.for.unity/releases/tag/v1.0.0)
- `XeSS` / `DLSS`: platform-gated backend slots in `ETemporalBackend` that advertise explicit hardware requirements and resolve deterministically through `FSR -> STP -> Native` when unavailable on the active host.

`TemporalReconstructionSystem` (`Runtime/Temporal/`) resolves per-camera `TemporalFrameRequirements` in `PrepareCamera` from 4 authored asset settings (`backend`, `mode`, `quality` across 5 fixed tiers `UltraPerformance..UltraQuality`, `sharpness`) and per-camera `ETemporalCameraOverride` (`FollowPipeline`, `ForceNativeAA`, `Off`). Upscaling applies to every temporal camera, Game and Scene view (`CameraRenderPolicy.TemporalInput`; previews and probe faces are not temporal), and `CameraDimensionDescriptor` freezes `internalSize` and `displaySize` once per frame; Scene view overlays read display-grid depth (§13, `RasterEditorDisplayDepth`), and `CameraUniform` uploads `View_TemporalParameters.x` (`ViewTemporalMipBias()`) per view so surface shaders and Shader Graph apply negative mip bias in O(1) without per-texture state mutation. Every backend keeps sharpening display-only into `TemporalOutputBuffer` while writing unsharpened color to unified `TemporalHistoryColor` for `TemporalColorSource`. Both outputs use the scene's `B10G11R11_UFloatPack32` HDR format. Native stores its fractional sample count in a separate `R16_SFloat` camera history. The derived screen-space color pyramid keeps premultiplied radiance and fractional coverage.

Shader imports, moves and removals invalidate the resource epoch. Before camera preparation, the runtime resource owner rebuilds the kernel table and its temporal planner together. It publishes one resource revision after validation succeeds. A failed rebuild leaves the previous revision intact and reports the owning resource error. The Asset and Camera Inspectors use the same capability rules through an Editor preview cache keyed by the current temporal shader and STP noise bindings and the resource epoch.

FSR validates each active stage's required textures and reconstructed-depth buffer before adding that stage to the graph. `PrepareReactivity` binds the scene Reactive Mask only in the keyword variant that reads it. Accumulation writes the public display output when RCAS is disabled; otherwise RCAS is the sole display writer. Both paths publish the same unsharpened public history from accumulation.

FSR and SGSR use the same FP32 FidelityFX RCAS display filter with its dark-center limiter. Both apply the FSR SDK strength curve to `Output Sharpness`. The filter samples the public `B10G11R11_UFloatPack32` history. Both shader assets keep a binding adapter so their resource availability is independent. Zero sharpness registers that history as the display target and does not run a sharpen pass.

The backends consume the camera's committed jitter phases in their respective conventions. FSR derives its phase count by truncating eight times the squared ratio of actual display width to render width. Orthographic jitter offsets the supplied projection. The depth callbacks use the camera's projection to recover positive eye distance. `TemporalColorSource` converts a hit from previous jittered space to the unjittered history grid by subtracting the previous jitter.

`CameraFrameState.ResolveHistoryReset` is the only writer of `EHistoryReset`, in this priority: a non-temporal camera (preview, probe face), a capture or validation lock (the Editor, or a player defining UNITY_ENABLE_CHECKS), no committed frame, a game camera that skipped a frame, a rolled-back previous frame, changed dimensions, a backend or mode switch (`BackendChanged`), or a cut or projection change. Passes read `resetsHistory` from `ViewContext`. Scene view uses the full pipeline; a gap in the global frame counter does not reset a live Scene view. Reset frames use zero jitter. Game cameras recycle history after a frame gap greater than one.

`OutputPlan` chooses a direct camera target or a display-linear intermediate before post-processing. `PostCombine.hlsl` is the only grading, exposure, bloom, vignette and grain implementation. When no linear consumer exists, that draw also encodes and writes the imported camera target. Hardware-sRGB UI then blends on that target. HDR UI, a debug view, Editor overlays and a requested linear capture keep `DisplayColorBuffer`. A later draw encodes it. Encoded targets are never published as linear buffers. Debug view runs after post processing and before the Editor overlays, only when a debug view is active, and writes a linear quantity into its own target (§5); it is not a second encoder. One table indexed by `EDebugView` (`DebugViewPassUtilityData`) gives each view its `EDebugViewKernel` and the graph keys of its optional input; the kernel is also the bind set. The first registered key is read, and a view whose input is absent (or a probe atlas view with no probe) uses the Missing kernel. `DebugViewPass` and the `PipelineKernels.debugView` kernels compile only under UNITY_EDITOR or UNITY_ENABLE_CHECKS, as does the call; `EDebugView` and the debug settings stay in every build.

`ImportBackbuffer` brings the camera target into the graph. An imported resource is not created or released by the pool. Player cameras that target a display resolve sRGB from `Display.requiresSrgbBlitToBackbuffer` when no render-texture format is known. HDR reads the active swapchain format, gamut and paper white. Linear Rec.2020, PQ Rec.2020 and linear Rec.709 scRGB are separate encodings. HLG is not available through Unity's color-gamut API. While HDR output is active the pipeline owns automatic tonemapping and restores it on exit.

Screen-space overlay UI records for a Game camera with no target texture, with `CreateUIOverlayRendererList` and `DrawRendererList`; it is not `DrawUIOverlay`. On the linear-intermediate path it draws into `DisplayColorBuffer` before encoding. On the direct path it draws into the hardware-sRGB target. Scene view does not draw that list. Screen-space camera and world-space canvases use the T2 renderer list.

`ReactiveMask` is an R8 attachment allocated for temporal backends that declare `requiresReactiveMask` when translucent objects write reactive weights. The first translucent color pass clears it even when it draws nothing. Later passes load it. Non-temporal cameras omit the attachment.

### Contracts

- On the compute side the jittered reconstruction matrix is `Matrix_*FlipYJitter*`. Motion vectors are jitter-free; `SV_POSITION` uses the jittered view-projection, the clip positions used for velocity do not.
- A non-finite, behind-camera or off-screen motion result is encoded as the finite RG16F marker `(2, 2)` and rejected before temporal or screen-space history sampling. Temporal backends select motion and depth from the same surface sample; interpolating the marker with valid motion does not establish a valid history reference.
- History reprojection follows sampled UV. Backends whose reference uses previous-minus-current vectors receive the negated InfinityRP velocity. Invalid history has zero weight and only accepted samples may contribute.
- Public history is unsharpened linear HDR. Native blends in linear RGB. Each imported backend owns the space, weights and encoding of its reference accumulation. Display sharpening writes `TemporalOutputBuffer`.
- Native renderer-list draws use `unity_MatrixPreviousM` and skinned previous positions. The pipeline keeps no second native pose history, sets no per-renderer property blocks and never substitutes another camera's latest object pose.
- Encoded targets never alias `PostProcessBuffer` or `DisplayColorBuffer`. A later output draw encodes an already composed buffer and does not grade again. Read-only post bypass may alias its source. An overlay writer requires its own target.
- The backbuffer enters only through `ImportBackbuffer`; `RTHandle.SetTexture` is internal to Core RP; rebinding reallocates when the identifier changes. `ReactiveMask` has no standalone clear dispatch.
- Editor overlays depth-test against `DisplayDepthBuffer`, recorded only when an overlay needs it. The camera depth serves only at display size without jitter; otherwise `RasterEditorDisplayDepth` (Editor-only) redraws the frame's opaque depth lists (main, two-stage recovery, renderer list) on the display grid with the unjittered view (`CameraUniform.CreateViewUniform(unjittered: true)`) and restores the camera's view constants, so gizmo occlusion matches the unjittered silhouettes at every jitter phase. Resampling jittered depth cannot: the silhouette texels move with the jitter. `TAAConfidenceBuffer` is created only when `debugView != None` or this frame's capture requests confidence. Capture changes neither debug view nor history.
- The Scene view wireframe covers every surface the frame draws, `MeshComponent` entities included, which Unity's wire overlay renderer list cannot see because they are not Renderers. `RasterEditorDisplayDepth(wireframe: true)` rasterizes the same opaque depth lists as lines (`RGRasterEncoder.SetWireframe`) into `SceneWireDepthTexture`, and `RasterSceneWireComposite` paints the lines onto the display color: Shaded Wireframe (`ESceneWireMode.Overlay`) keeps a line within 0.5% eye depth of the shaded display depth; Wireframe (`ESceneWireMode.Only`) replaces the image with the camera background and the lines, and the line depth is the gizmos' `DisplayDepthBuffer`. Unity turns `GL.wireframe` on around a Wireframe-mode Scene view render; `Render` switches it off for the whole frame and back on after submission (`EngineWireframeSuspension`), so every draw sees the state of a shaded view. A command-stream `SetWireframe(false)` while the engine state is on left the wire passes without lines on Metal. The engine state still reached a draw recorded at the start of the frame (a `beginContextRendering` callback), so the render graph also starts every raster pass outside a native group filled (`SetWireframe(false)`); a pass that draws lines enables them in its execute.
- Explicit Unity camera targets are imported by identifier.

## 14. Editor and capture

Editor windows, inspectors and debugger panels are specified in [Docs~/Manual/editor.md](Docs~/Manual/editor.md) and [Docs~/Manual/rendering-debugger.md](Docs~/Manual/rendering-debugger.md). They use Unity Editor IMGUI and Editor styles, plus one UI Toolkit drawer for the default Volume profile. `MeshComponentEditor` embeds cached `MaterialEditor` inspector foldouts and interactive material preview controls (including a slot selector for multi-material components). `InfinityRenderPipelineAssetEditor` uses `InfinityInspectorGUI` helpers to organize settings into 8 capability-aware categories with `EffectivePipelineConfiguration` fallback statuses, an interactive 1–4 Cascade Split ratio bar, power-of-two `px` resolution popups, unit suffixes (`m`/`%`) and `MiB` VRAM readouts; `SkyLightEditor` provides inspector validation for `SkyLight` (`ESkyLightSource`). `InfinityDebugDisplaySettingsRendering` reports live surface/format/TRC/reflection/decal/analytic-shadow telemetry. The package does not define a visual design system.

Diagnostics compile only inside `#if UNITY_EDITOR || UNITY_ENABLE_CHECKS`: capture, the Rendering Debugger integration (`InfinityDebugDisplaySettings`, `EDebugView` and the per-camera debug view, panel counters, pass timings, the mesh backend override) and the debug kernels of SSR, SSGI and TAA. The static check `diagnostics` rejects their symbols outside `#if UNITY_EDITOR || UNITY_ENABLE_CHECKS`; A release build keeps only two inputs whose shape is fixed elsewhere, at constant values: `OutputPlan.debugOutput` (false) and the `SSRParameters.debugMode` record field (0). The pipeline reaches them only through `PipelineDiagnostics`, outside the measured frame scope: validation scenarios register `PipelineFrameObserver`s on load, the render graph exposes one `IRGExecutionObserver` slot, and normal-frame capture runs at a fixed place in that dispatcher. Diagnostic components (`LivenessMarker`, `TemporalValidationCamera`, `CameraMovement`) keep their classes and serialized fields in every build, with their behavior compiled only for diagnostics. `RenderCaptureService` records normal-frame copies through graph transfers into session-owned staging. The evidence, producer, recorded and submission frames are the `FrameContext` frame. `completionFrame` is `Time.frameCount` when the readback callback runs; that clock is not the recorded frame. A beauty capture fails when `CameraSetup.debugView` is not `None`. `RenderCaptureRequest.allowDebugView` records that view on the frame evidence and leaves the post buffer as the post output. It does not replace `camera.targetTexture` and does not call `Camera.Render`. Capture selects an explicit Game camera, or the single active Game camera. Requests for fixed dimensions can set `captureRegionOnly` to copy and read back only the scaled source rectangle. The receipt records its origin and source descriptor. Identical screenshots of a Game view that is not redrawing are not liveness evidence: use Play mode or a differing pair. Lighting is captured from `sceneColor.opaque` before the translucent passes draw into the scene color. Debug view and history are left unchanged.

Automated Editor commands use the CLI adapter under `Editor/Cli`; its safety rules and the capture rules are in AGENTS §5. Capture does not query a retired semantic name at frame end.

## 15. Integration boundary

The ownership audit is [Docs~/Project/Audit/UnityIntegrationAudit.md](Docs~/Project/Audit/UnityIntegrationAudit.md). The rules that follow are the architectural boundary.

Native renderer content uses Unity culling and renderer lists. Custom mesh content uses `MeshWorld`. Ray tracing adapts native geometry through the public explicit-instance API of Unified Ray Tracing. Native renderer identity and custom draw generation are different. A mesh asset is not an instance identity. Native scene changes do not wait for a mesh-world revision.

Adaptive Probe Volumes are bound with Core RP's `ProbeReferenceVolume` APIs on the pipeline command buffer before the graph records. One integration owns initialization and cleanup. A material samples probes in world space. The pipeline does not upload a per-instance probe record for mesh content.

Shader Graph access is confined to `Editor/ShaderGraph/`. Runtime code does not reference Shader Graph internals. No other assembly uses an asmref, reflection into Unity internals, or a spoofed friend name for this purpose.

Custom VFX Graph outputs are unsupported. Particle systems use the translucent renderer list.

### Contracts

- Shader Graph 17.6 keeps `Target` and `SubTarget` internal. The Infinity target compiles into `Unity.ShaderGraph.Editor` through the single asmref at `Editor/ShaderGraph/` and references Infinity by strings, which `static_check.py` checks. Runtime does not depend on it.
- Adaptive Probe Volumes are bound with `ProbeReferenceVolume.BindAPVRuntimeResources` and `UpdateShaderVariablesProbeVolumes` before the graph records; no graph encoder exposes a `CommandBuffer` for that bind. Enable and disable of an entity each pair with one unregister, including disable followed by destroy.
- Native renderer content keeps lightmaps, legacy probes, light-probe proxy volumes, shadowmask and motion on Unity renderer lists. `MeshComponent` never discovers or changes a renderer and stores no lightmap or CPU per-instance probe data.
- Additional-data components own only Infinity extensions. `ObjectFactory.componentWasAdded` adds them with Undo when a native camera or light is created, and the camera inspector prepares its data. The light inspector binds native settings, including color temperature, to `Light` and reads missing or unauthored extension data without changing it. An explicit Infinity edit adds or authors only the affected lights with Undo. The new data preserves a bare light's distance and shadow-filter behavior. Staged Infinity edits open one Undo group per edit or coalesce continuous drags while the same `hotControl` and Undo group stay active. Editor load, reload and scene save do not regenerate hidden data. Terrain sector regeneration is an explicit inspector action with Undo and prefab tracking.
- Unified Ray Tracing's explicit-instance API is owned frame-once by `RenderContext.rayTracing` before the camera loop, maintaining dual-track incremental BVH residency (`MeshWorld` section cache + LOD0 handles and event-driven native `MeshRenderer` tracking, zero per-frame `ClearInstances()`, and `ResourcePool` scratch buffer retirement via `FlushRetired`). Instance handles are opaque (the compute backend obfuscates them, negative values included), so a native instance's handle is valid exactly while it is active and no handle value is a sentinel. Importing a ModelImporter asset or a Mesh main asset updates its Mesh objects in place, invisible to reference tracking and to the backend's BLAS cache keyed by EntityId, so `MeshImportNotifier` advances an import epoch and the next sync calls `ClearInstances()` once and registers every instance again. Its persistent-scene scope is transient and released with `RenderContext`; `InfinityRenderPipelineRayTracingShaders` holds serialized shader references and `RayTracingResourcesStripper` strips them in Player builds when ray tracing is disabled across active pipeline assets. Valid hardware ray-tracing assets that are not yet integrated are kept.
- `SupportedRenderingFeatures.active.rendersUIOverlay` is true. Custom VFX Graph outputs stay unsupported: no friend-assembly shim and no Package Cache patch.

## 16. Limits present in the source

These are properties of the current implementation that no subsystem section states, not a verification record. [Docs~/Project/Status/FeatureStatus.md](Docs~/Project/Status/FeatureStatus.md) states what has actually been executed. None of them is hidden behind a fallback, a disabled pass or a dummy resource.

- The material conversion wizard reports the source maps Surface cannot represent: metallic-gloss and HDRP mask packing, detail, height and parallax maps.
- Shader Graph scene depth is available in decal graphs, scene color in T1, and the fog node returns no fog. Graph motion is rigid. Shader Graph Unlit and Decal materials have no mesh-instancing path, so `MeshComponent` does not draw them.
- Pre-integrated skin replaces the cosine of point, spot and directional lights only; rectangle, disk, line and tube emitters keep the Lambert response.
- Hair is the Fiber model shaded forward, with no deep-opacity self-shadowing; its GBuffer proxy carries a view-facing normal, so SSR, SSGI and occlusion treat a hair pixel as a surface facing the camera.
- The terrain add pass contributes the weighted base color of its layers only and applies no decals; the first pass owns normal, roughness and metallic of a terrain with more than four layers. Unity Terrain does not set `_NORMALMAP` or `_MASKMAP` on `InfinityPipeline/TerrainLit` on its own when layers carry normal or mask maps (observed on `Scene_Landscape`: six normal-mapped layers leave only `_TERRAIN_INSTANCED_PERPIXEL_NORMAL` active); `InfinityTerrainLitGUI` updates those keywords during layer editing.
- Surface tiles every map by `_BaseMap_ST`. Transmission is thin-sheet diffuse transmission; there is no thickness-dependent volume transmission.
- `MeshComponent` Receive Shadow and Affect Indirect Lighting are stored on the entity, and no pass reads them.
- Visibility is evaluated once per view batch by CPU `MeshCellCullingJob`; under GPU Indirect, occluded views add a GPU Hi-Z pass (`ComputeMeshView`) that tests surviving entities against the depth pyramid without re-evaluating frustum planes or LOD. The CPU Direct backend tests no occluder, so occluded views on CPU Direct submit instances that Hi-Z would reject; depth testing hides them and only draw count differs. For a view whose pass table splits across State-key passes on GPU Indirect and `TranslucentColor` passes on CPU Direct, both consume the same CPU batch culling output.
- The light and reflection-probe complexity views count clustered-loop visits, not lights that shade the pixel.
- The Scene view wireframe draws the opaque depth lists only: translucent surfaces and renderers whose shader has no `RasterDepthPass` have no lines, and its line color is Unity's default wireframe color, not the Preferences value.
- Unity Prefab Overrides can apply or revert the native Light and additional light data independently; a partial shape override can leave the native carrier out of sync with the authored shape.
- Light editor transaction rollback uses Unity's group-wide Undo API. Newer groups recorded by reentrant callbacks can be within the rollback range.
- Several recorded passes can contain no draws (`RasterDBuffer` without a DBuffer shader, `RasterLocalShadow` without local casters). Frame Debugger may omit them. Cascade shadows still bind their target when the draw count is zero.
- Hi-Z, half-resolution geometry, lookup tables, light masks and the screen-space producers are async-eligible where the device allows. Overlap has not been measured. The graph compiler does not hoist async-eligible work ahead of its record position, so SSR and SSGI, recorded after the shadow window and before deferred shading, cannot overlap the shadow window on an async device; recorded ahead of the shadows they cost Scene_Spazon about 7 ms of GPU time on a device without async compute. Hoisting belongs to the compiler once an async device measures a gain.
- Direct GBuffer decals soft-blend albedo and metallic after the geometry draw. Roughness, specular and the octahedral normal stay unless Replace Normal clip-replaces the affected channels (`RasterDirectDecalReplaceAPass` / `RasterDirectDecalReplaceBPass`, split because Unity 6.6 ShaderLab rejects per-target property `ColorMask [_Prop] <rt>`). Use the DBuffer target for soft roughness and specular. Unity 6.6 ShaderLab rejects the dual-source blend factors needed to preserve coverage and write the GBuffer alpha channels in one draw per target. Direct decals keep the indirect diffuse of the surface beneath. DBuffer and clustered decals apply before indirect diffuse is stored.
- Wind: cached local shadows (`OnEnable`, `OnDemand`) keep the deformation of the frame they rendered; directional and every-frame shadows follow it. Native renderers keep their mesh bounds, so a large displacement can be culled at the screen edge, and Unity 6000.6.11f1 (Direct3D 12) does not draw native renderer object motion vectors from the material override tag `AlwaysRenderMotionVectors` in `MotionVectorGenerationMode.Camera`, so native wind `MeshRenderer` components require `MotionVectorGenerationMode.Object` (`MaterialRouteUtility` still sets `AlwaysRenderMotionVectors`); `MeshComponent` grows its bounds and enters the motion pass itself. Normals are not deformed. Ray tracing (RTAO), Scene-view picking and the selection outline see the undeformed mesh. Static batching bends batched meshes about the world origin (the Render Pipeline Wizard clears the flag). Wind time wraps every 4096 s, one visible step. LayeredSurface, Hair and Shader Graph have no wind.
- Clustered decal maps are resampled into square array slices of one resolution and sampled trilinear with repeat wrap: a map's own filter and wrap modes do not reach clustered decals, and a map without mips aliases in the smaller mips of its slice. A Shader Graph decal cannot be clustered.
- `_StencilRefGBuffer` defaults to the deferred reference; a Forward material whose route was set by script without `ApplyPassState` is shaded by deferred and then by forward until its pass state is applied (the inspector and `Tools/AssetUpgrade~` apply it). The image is the forward result; the cost is one deferred evaluation per such pixel.
- Screen-space scattering extracts diffuse as Scene Color times its diffuse share, so a scattering pixel's specular chroma enters the blurred diffuse in proportion to that share.
- The forward diffuse share is 8-bit. Screen-space scattering is its only reader. A deferred pixel stays at 0, so scattering does not use it. Deferred occlusion and SSGI scale the whole indirect term in the blend.
- Custom depth is not allocated. A user pass that only marks pixels uses stencil bits 3–7. A depth target for marked renderers is not created.
- Indirect irradiance in the geometry draw is baked only (`EnvironmentIrradiance`: lightmap, APV, probes or sky). The pipeline asset has no Baked / APV / SSGI / ray-traced irradiance enum, no half-resolution irradiance target, and no keyword that strips the geometry write. Screen-space indirect diffuse still replaces the occluded indirect term inside deferred and forward shading. It is not that project mode. Lightmaps stay in effect.
- Forward shading tests each renderer's own light channels; deferred shading uses all channels when the asset disables Rendering Layers.
- Ray-traced ambient occlusion Player shader load is unverified.
- Compute ray tracing (RTAO without hardware ray tracing) registers each mesh through CoreRP `ComputeRayTracingAccelStruct`, which adds `GraphicsBuffer.Target.Raw` to the mesh's index and vertex buffer targets so its kernels can read them. Unity then marks an imported FBX mesh subasset dirty in memory; such a subasset has no save path and its file stays byte-identical. The pipeline neither copies meshes nor clears the flag. Whether an editable `.asset` mesh is rewritten on the user's next save is unverified.
- A pipeline whose capabilities record neither TAA nor super resolution still jitters a temporal camera and lets history features record: `CameraRenderPolicy.temporal` decides jitter and history, not the capabilities. Only the desktop pipeline runs today.
- `CameraFrameState` in the frame infrastructure owns the desktop pipeline's shadow and light-loop constant buffers (`ShadowUniform`, `LightLoopUniform`) and its combine-LUT cache, so every derived pipeline allocates them per camera; per-camera state of a derived pipeline has no slot of its own yet. `pipelinebase` lists these as the allowed exceptions.
- Combine LUT writes Rec.709 linear and dispatches only when the grading key changes. The key holds only film and grading parameters: no output setting reaches the LUT shader.
- Image-regression baselines are per graphics API, not per GPU vendor, and are absent until recorded on a verified Editor.
- Validation scenes for decals, local lights and translucency have shown sky bands, dark triangles and cube blotches. The cause is not established.
- With the Scene view and the Game view both rendering, `infinity_cpu_markers_start` counts managed allocations inside whichever marker is on the stack. The 2026-11-18 Scene_Spazon probe, Release, warmup 120, sample 30, recorded Game 1 and SceneView 7 allocations per call on GPU Indirect, camera still and moving, and Game 71 and SceneView 7 on CPU Direct. Every stack is `ProfilerSession::EnablePlaymode` → `ScriptingProfiler::WalkScriptingMetaData` → `mono_string_new`, or `NativeInputSystem.NotifyBeforeUpdate`. A Game-only probe's steady windows are 0, and `nativeSubmitAllocations` is 0. The longer CPU record covers more of the same profiler walk, which is why its Game count is higher. `EmitWorldGeometryForSceneView`, `CreateGizmoRendererList` and `Handles.ShouldRenderGizmos` remain Editor calls on the Scene-view path; they are not the owners of these bytes.
