# Changelog

## [0.5.0] - Unreleased

Verification state is recorded in [Docs~/Project/Status/FeatureStatus.md](Docs~/Project/Status/FeatureStatus.md). Historical upgrade records are archived under Docs~/Record/History.

### Changed
- `InfinityAdditionalLightData` is the only light: it owns shape, color, intensity, range, angles, shadow settings, cookie and caster layers, and mirrors them to the native `Light`. A `Light` without it is not rendered; the Wizard and `Tools/AssetUpgrade~` add it with the light's current values.
- The sky ambient is energy-exact: under a uniform sky of radiance L a white surface reflects L. It is about 2.6 times dimmer than before.
- The ray tracing scene is built in a frame-scope graph before the first camera when global illumination traces it, and carries an instance record, a transform and its geometry per instance.
- The composition compiler is version 6: surfaces gain the `RasterSurfelCapturePass` that global illumination evaluates materials with. Every `.infinityshader` imports again.
- Feature status is one table of current state per feature and API instead of a measurement diary. The dated sections moved unchanged to `Docs~/Record/History/FeatureStatus-log-2026-12-23.md`; a new result replaces its cell, and `static_check docsize` (formerly `agentsize`) bounds the page.
- Every C# type and member states its access modifier, as `Docs~/Project/Style/Type.md` requires. The modifiers are the ones C# already applied, so no accessibility, serialized field or behavior changes; `static_check accessmodifier` rejects a new omission. The composition compiler's sources changed with it; its ShaderLab did not.
- Living documents quote only names the package contains: `static_check docsymbols` checks the identifiers and paths of AGENTS, ARCHITECTURE, README, the Manual and Style. The four CLI start commands with a `requestPath` name the request type in their description.
- A local light's receiver view-depth shadow fade uses that light's shadow distance (`LightRecord.misc.w`, `LightShadowDistance`); with no per-light distance it is the asset's, as before.
- Shadow visibility takes the receiver's geometric facet normal: `PrepareLightVisibility` takes `receiverNormalWS`, `DirectionalLightVisibility` and `LocalLightVisibility` no longer take a shadow normal, and shading models no longer declare `ShadowNormal`. Custom shading models and shaders that call these functions must follow.
- Surface shaders are compositions: `.infinityshader` files and `.infinityshaderlib` libraries compiled in memory by `InfinityShaderImporter` (`ShaderUtil.CreateShaderAsset`, main object `MainAsset`) with an engine-free compiler that lays out one `UnityPerMaterial` block for every pass. `InfinityLit` and `InfinitySkin` become `InfinityPipeline/Surface` (the Lit GUID), and Unlit and the four terrain shaders keep their GUIDs as compositions. Material properties use canonical names (`_BaseMap`, `_NormalMap`, `_MaskMap`, `_OcclusionMap`, `_EmissionMap`, `_Metallic`, `_AlphaCutoff`); `Tools/AssetUpgrade~` upgrades existing materials and references.
- The HLSL library is layered: BSDF lobes without `saturate`, light samples and visibility, baked lighting, environment queries and screen-space composition, `SurfaceData` and its blends, one shading model per program (Surface or Fiber), the light loop, and one shading core per pass family that compositions and Shader Graph share.
- Every GGX lobe takes its environment albedo from a runtime DFG table (`R16G16B16A16_UNorm`) and multiple-scattering energy compensation, for direct and image lighting; `EnvBRDFApprox` is gone. Deferred shading rebuilds the Surface model from the GBuffer proxy.
- Screen-space and lighting keywords are `INFINITY_AO`, `INFINITY_SSGI`, `INFINITY_SSR`, `INFINITY_CONTACT_SUN`, `INFINITY_CONTACT_MASK`, `INFINITY_RASTER_REFLECTION` and `INFINITY_ANALYTIC_SHADOW` in every surface-shading pass, set by `SurfaceLightingInputs` per consumer; forward shading reads raster reflection volumes.
- Lit translucent stages shade with the forward model, premultiplied, with coverage and transmittance as separate inputs, and request the renderer's baked lighting.
- Material routes come from shader tags (`InfinityRoutes`, `InfinityForwardKeywords`, `InfinitySubsurfaceKeyword`, `InfinityTextureKeywords`); a forward-only feature keyword decides the route, and texture keywords follow assigned maps (`MaterialKeywordUtility.ApplyTextureKeywords`).
- Terrain draws a depth prepass; its GBuffer tests `ZTest Equal`, DBuffer decals project onto it, and basemap generation adds `_MetallicTex`.
- Shader Graph Lit passes call the shared pass cores and the Surface model and carry `InfinityMeshInstancing`, so `MeshComponent` draws Lit graphs.
- The diffusion profile buffer is uploaded by `ShadingLookupTables` whenever a profile exists.
- Raster reflection volumes take their cube, intensity, shape (box or inner sphere), metric blend distance, projection proxy and capture origin from `InfinityRasterReflectionVolume`; the cube is GGX-filtered into the probe atlas in a slot pinned while the volume is enabled, and `InfinityPipeline/RasterReflection` (formerly `InfinityRasterReflection`, same GUID) samples it at the surface roughness through the projection code the probes use (`ReflectionProjection.hlsl`). `ProbeModule` is the only writer of the volume's renderer property block. `Tools/AssetUpgrade~` converts blend distances and moves cube and intensity from the material.
- Decals take their look from `InfinityPipeline/Decal` (formerly `InfinityDecal`, same GUID; inspector `InfinityDecalGUI`): base map and color, a tangent normal map in the projector frame, a mask map (R metallic, G occlusion, B material opacity, A roughness) and Affect Base Color, Normal and Material, encoded identically by the DBuffer, GBuffer and clustered paths (`DecalLook.hlsl`). `_MainTex` is `_BaseMap`, `_Specular` is `_SpecularLevel`, and `_Occlusion` is gone (fold it into the base color). Clustered decals read their renderer's material instead of the removed `clustered*` component fields, sample their maps from three persistent texture arrays (`DecalTextureArray`, sized by the asset's `decalTextureResolution` and `decalTextureSlots`) copied by raster passes bound to one mip and slice, and the record is 144 B. Replace Normal clip-replaces only the GBuffer channels the decal affects (split into `RasterDirectDecalReplaceAPass` and `RasterDirectDecalReplaceBPass`). An array takes its memory once a clustered decal uses a map of its kind, and a reimported map is copied again. A Shader Graph decal declares `_DecalTarget` and `_DecalReplaceNormal` and uses the decal inspector. `Tools/AssetUpgrade~` renames the decal properties and turns each clustered look into a material.
- The reflection probe atlas, the light cookie atlas and the decal texture arrays share one content transaction (`AtlasContent`, `TextureSourceState`, `AtlasUploadQueue` in `Runtime/GPUResource`).
- A render-graph color attachment can bind one mip and array slice; such a pass runs outside native render-pass groups.
- Wind: Unity WindZones with `InfinityAdditionalWindZoneData` (added with the zone in the Editor; gust wavelength) blow on Surface materials with the `_WIND` feature and the new Foliage preset. `WindModule` picks the strongest directional zone and four spherical zones once per frame, the same for every camera, and keeps the previous frame's wind for motion vectors; `Geometry/WindDeformation.hlsl` leans the trunk about the pivot without stretching, sways branches and leaves by vertex color, and clamps to `_WindMaxDisplacement`. A composition feature declares `displacement _Bound` (tag `InfinityVertexDisplacement`): mesh components with such a material enter the motion pass and grow their world bounds by the bound (`MeshEntityBounds`, its world margin; `MeshWorldUpdate.SetEntityMobility` takes it), and `ApplyPassState` sets the material tag `AlwaysRenderMotionVectors` (native `MeshRenderer` wind surfaces still need `MotionVectorGenerationMode.Object` for motion vectors because Unity ignores that tag in Camera mode). The Render Pipeline Wizard registers wind zones and clears static batching on wind surfaces. The package declares the built-in Wind, Terrain and Physics modules (local volumes take a BoxCollider).
- Native RenderPass groups keep subpass `ProfilingScope` markers strictly inside `BeginRenderPass`–`EndRenderPass`, declare explicit `ReadTexture` on depth readers (`RasterDeferredShading`, `RasterCameraMotion`), and wrap FSR/STP/SGSR/Native work under `ComputeTemporalReconstruction`.
- Material Preview cameras (`CameraRenderPolicy.physicalAtmosphere == false`) prefilter the selected probe, `unity_SpecCube0`, custom reflection, or studio gradient into shared `AtmosphereGGXPrefilter` / `AtmosphereSkySH` and composite the backdrop without extra surface shader variants.
- Unified the Motion Pass `Name` and `LightMode` to Unity standard `"MotionVectors"` across the surface shaders, Shader Graph, `MaterialRouteUtility`, `InfinityShaderStripper`, and `InfinityMeshPasses.Motion`, added `ObjectSurfaceVelocity(..., unity_MotionVectorsParams)` to zero `ForceNoMotion` velocities, initialized `unity_MotionVectorsParams = float4(0, 1, 0, 0)` in `SetupInfinityInstance()`, restored `new RenderTargetIdentifier(texture)` for depth-stencil attachments in `RGExecute.BeginNativeGroup`, and restricted `RGPass.SetInputAttachment` to color attachments while keeping `RasterCameraMotion` on `ReadTexture(depthTextureHandle)`.
- Screen-space reflection and indirect diffuse share pipeline-wide `HistoryDepthBuffer` (`R32_SFloat`, written with Hi-Z Mip 0) and ping-ponged `HistoryGBufferB`, downgrade history age to `R8_UNorm` (`0..64` exact) and `SSRHitDistance` to `R16_SFloat`, and validate `TemporalColorSource` across frames by depth.
- Screen-space indirect diffuse decouples surface facing from hit confidence, adds soft-knee firefly clamping, filters history temporally against shared depth/normals with Reinhard-luma clipping, and denoises with a 3-pass SVGF variance-guided A-trous filter (`AtrousFilter.hlsl`, steps `1, 2, 4`) before a relaxed bilateral upsample.
- Whenever GTAO or RTAO is active, deferred, forward and Shader Graph environment specular apply Lagarde roughness-aware specular occlusion without re-occluding SSR.
- Unified Temporal Reconstruction uses AMD FidelityFX SDK 2.4.0 (FSR 3.1.6), Unity Core RP STP, and Qualcomm SGSR v2 for temporal reconstruction. FSR and SGSR share the FidelityFX display RCAS filter and strength curve. The display filter reads private HDR before quantization. Shared temporal history remains unsharpened.
- Temporal display and shared history use packed `B10G11R11_UFloatPack32` HDR. Native keeps fractional sample count in a separate `R16_SFloat` history. SSR and SSGI preserve premultiplied radiance and confidence in their recursive histories using two `RG16F` slices, and the shared color pyramid retains fractional coverage across mips.
- Shader imports publish the runtime kernel table and temporal planner together. FSR reports the stage and missing binding when an active stage lacks a required texture. The Reactive Mask variant and optional RCAS retain their configured behavior.
- The Temporal Inspectors report effective backend, mode and quality. Render capture records packed HDR and can read back a bounded region for consecutive-frame comparison.
- Direct3D 12, Vulkan, and Metal are the target graphics APIs. The Surface Stencil debug view uses Unity Core RP's stencil plane decoding.
- Deferred emission checks the pixel's stencil before adding to Scene Color. A forward pixel keeps the emission it already received in its forward draw even if the separate emissive pass is still enabled on the material.
- Deferred shading is a full-screen raster pass (`Blend One SrcAlpha`, stencil Equal bit 1). Geometry writes indirect diffuse only. `RasterEmissivePass` adds emission afterwards for deferred materials. The sideband's R channel is the forward diffuse share, read only by skin scattering. Scene Color stays load/store because the atmosphere still reads and writes it in place. The plain account is [Raster deferred shading](Docs~/Project/Status/RasterDeferred.md).
- There is no custom depth target. Indirect irradiance in the geometry draw is baked only; the asset has no APV / SSGI / ray-traced irradiance mode.
- A drawn decal material's `_DecalTarget` selects DBuffer or GBuffer. Use GBuffer to blend albedo and metallic, and DBuffer to also blend roughness and specular. Replace Normal uses a separate clip pass to replace the encoded normal.
- Clustered decals change albedo, normal and the other surface fields in the GBuffer and forward passes before indirect diffuse is stored. Deferred shading no longer retints them.
- Mesh draws and renderer draws use one shader: mesh draws use procedural instancing (`SetupInfinityInstance`); renderer draws keep the SRP Batcher.
- Stencil bits 3–7 belong to user passes. Pipeline stencil ReadMask and WriteMask stay inside `0x07` (bit 0 object motion, bit 1 deferred, bit 2 subsurface).
- One opaque color path for deferred and forward. The geometry draw writes GBuffer A (`R8G8B8A8_SRGB` albedo, roughness), GBuffer B (`R8G8B8A8_UNorm` octahedral normal, metallic, specular), Scene Color (`B10G11R11_UFloatPack32` indirect diffuse from the lightmap, probes or the dynamic sky, times material occlusion) and, only when a reader records, an `R8G8B8A8_UNorm` sideband: forward diffuse share, baked visibility of two mixed directional lights, four light channels and the skin profile. The stencil only admits passes: bit 0 object motion, bit 1 deferred, bit 2 subsurface. The formats are fixed; an unsupported device or more than 15 diffusion profiles makes the pipeline constructor throw. Depth is `D24S8` or `D32FS8`.
- Deferred shading is one raster pass after SSR and SSGI. It blends direct light, environment and screen-space indirect over the stored indirect diffuse. Forward materials write their complete shading, emission included, in one draw. The separate screen-space composite pass is gone.
- Every history drops depth: TAA, super resolution and GTAO keep color only, SSR and SSGI surface metadata is `R32_UInt` (normal, age, valid), the temporal color source no longer checks depth, and motion is `RG16F` velocity only.
- Light channels are four bits (`ERenderingLayer.Everything = 0x0F`); a higher bit throws. Baked visibility comes only from the first two Mixed + Shadowmask directional lights (`LightRecord.bakedVisibilitySlot`); local lights never read the shadowmask, and a third mixed directional light is reported.
- Screen-space subsurface scattering applies to `_SUBSURFACE_SCREENSPACE` surfaces only, as two stencil-tested full-screen draws after forward shading (extract, then Burley scatter blended `One SrcAlpha`). Diffusion profiles gain `thickness`; profiles are 1..15.
- Every full-screen draw is `DrawProcedural` with three vertices from `SV_VertexID` (`FullScreenTriangle.hlsl`).
- `D_Beckmann` divides by `NoH⁴`, as the Beckmann distribution requires; it divided by `NoH²`.
- Terrain is deferred only; its forward passes, which overwrote the deferred result, are removed.
- Render passes are standalone `internal sealed class XxxPass` types instead of members of the partial `InfinityRenderPipeline`. Each receives the graph, the resource tables, the settings and the caches, observers and passes it uses in its constructor; the pipeline builds one instance of each and records them in the same order. Cookie, reflection-probe, cached-shadow and atmosphere observers and the diffusion profile buffer live in their passes; final output is `FinalOutputPass`; `HDROutputState.cs` moved to `Runtime/Pipeline/`. `static_check passroot` also rejects a pass naming the pipeline.
- Scene color stages are derived, not republished: `SceneColorKeys` (opaque, fogged, resolved, display) follows the features that record, producers write only their fixed keys, and the debug view writes `DebugViewBuffer` instead of replacing the post-process key. A capture of `PostProcess` now holds the post output, not the debug view. Screen-space reflection and indirect diffuse record at one position on every device, after the shadow window and before deferred shading; the async-only early position is gone.
- `RenderContext` is the pipeline-lifetime root (resource pool, scene world, render graph, atmosphere cache, Adaptive Probe Volumes, camera states, frame transactions). Passes never reach it; external tools read `pipeline.renderContext` instead of the removed `resourcePool` accessor and reflection on private pipeline fields.
- Scene registration: each authoring component (mesh, light, reflection probe, decal, terrain) registers in its own process-lifetime `ComponentRegistry`. A pipeline's `SceneWorld` derives one table per module from those registries and publishes every module in one transaction (prepare, commit, roll back together). Terrain LOD runs per view in `TerrainModule.ProcessView`, unchanged.
- Frame-rate scratch follows AGENTS R17: local shadow allocation, mesh residency and dynamic poses use `Allocator.Temp`/`TempJob`, the cached-shadow and atmosphere observers live with the pipeline, and `static_check framealloc` rejects managed allocation in frame- and camera-rate methods. Shadow caster slots are indexed by a `Dictionary` keyed on light and scene mask.
- Frame measurement exists only in Editor and Development builds and records each `Render` call with its camera types and native-submit allocations; `infinity_cpu_markers_start` accepts `includeSceneView` and reports allocations per camera type.
- Shadow caster answers follow the mesh world's revisions, so a static world is not walked every frame. The plain account is [CPU time](Docs~/Project/Status/CpuTime.md).
- A moving camera reuses one atmosphere queue observer. The plain account is [CPU time](Docs~/Project/Status/CpuTime.md).
- CPU time is recorded with separate pipeline, lighting, mesh and render-graph markers. The plain account is [CPU time](Docs~/Project/Status/CpuTime.md).
- macOS player validation uses one `BuildPipeline.BuildPlayer` path. Development keeps `Development | AllowDebugging`. Release omits both. The default evidence directory is the project's `intermediate/player-build`.
- `IntegrateAtmosphereRay` returns zero luminance when `Atmo_SunIlluminance` is zero, so the unit-illuminance `MultiScatteringLUT` contributes nothing on a camera without a directional light and the sky and sky irradiance are black.
- The `scalarupload` static check counts scalar `SetCompute*Param` calls per method and local function instead of per file, keeping the threshold at 8.
- Every GPU-RECORD struct has its sequential HLSL byte size in `Tests/Editor/GpuRecordLayout.generated.cs`. An EditMode test asserts `UnsafeUtility.SizeOf` matches that size, and the static check rejects a stale file. Constant-buffer register packing stays in the records check.
- Render-graph recording arrays and execution scratch share one arena per graph, grouped by element type and length. The contract is in [ARCHITECTURE.md](ARCHITECTURE.md).
- Render graph passes are one `RGPass<T>`. The four public handles keep kind-specific operations; shared Read, Write and Create declarations are one extension on `IPassHandle`.
- A mesh draw list is created inside the raster pass that consumes it, from the mesh view that pass receives as a parameter. `CreateMeshDrawList` declares the producer; compile places it after its inputs and at the start of the consumer's native group. `DeclareComputePass` and `DeclareTransferPass` are the graph slots. `RecordCamera` holds the camera's view handles, not draw-list handles; shadow passes cull one light view per slice; shadow list producers run immediately before the shadow group, and a frustum or light view's visibility producer at the start of the graph.
- Screen-space reflection rejects a history sample whose confidence is below half the current resolve, and does not let a kept history go darker than this frame's hit color. The blend weight stays this frame's edge fade. A dead history was covering that hit at the history weight and drawing the floor black in the SSR buffer.
- Screen-space reflection mixes like a single-ray trace: the blend weight is the mean screen-edge fade of the hits, and a miss does not enter that average. Temporal filtering changes the hit color only. The output alpha stays on this frame's edge fade, so a missed neighbor or an old history cannot bring the environment term back through the blend.
- Screen-space reflection and indirect diffuse accept a full-resolution depth step when the shared edge lies between the two texel depths and a neighboring triple is colinear within 0.25 of that step. `SCREEN_TRACE_RELATIVE_THICKNESS` selects 2% of eye depth instead and is not compiled into the production shaders. There is no Volume thickness. A debug ray miss stores an octahedral direction and why the march stopped: clip, behind a surface, or step budget.
- Screen-space reflection temporal accumulation clamps unpremultiplied hit color and hit confidence separately, then stores the product. Misses remain in the ratio estimate and do not widen either clamp interval. An empty trace sample records why it was dropped: facing, edge fade, invalid hit color, or a direction into the receiver.
- Screen-space reflection sample records follow the Halcyon raw output: unweighted radiance and confidence, plus `Dir * HitT` and a signed inverse pdf. Resolve rebuilds each hit from the sample's own origin. A linear crossing is kept only when the refined segment still crosses the texel it lands on.
- Screen-space reflection and indirect diffuse no longer take a surface thickness. Hi-Z and the linear march both hit when the ray segment crosses the raw-depth interval. A full-resolution texel uses its own depth for both ends. A linear crossing stores that texel's depth.
- Screen-space reflection trace writes a sample record per ray: unweighted radiance, hit confidence, UV, hit distance and pdf. Resolve rebuilds the receiver BRDF weight and does not sample color. The center pixel uses every sample; Poisson neighbors use sample 0. Facing failure, zero edge fade and invalid hit color are empty samples, so they no longer add estimator weight and punch the environment term out of the floor. A miss still adds weight with zero confidence.
- Screen-space reflection reconstruction stores hit-color mean and deviation. Temporal mixes surface motion and hit-point reprojection with `exp2(-10 * luma(dist))` and clamps to mean ± deviation. The old à-trous pass is a bilateral cleanup that runs only where that variance, smoothed with hysteresis 0.5, is high. Indirect diffuse traces inside the 8×8 binning group. Its denoise is two temporal-then-world-space stages, 6 m without normals and then 3 m with `saturate(dot)`, and each stage history is the combiner mix.
- Screen-space reflection and indirect diffuse trace 1 to 4 rays per work pixel (`Samples`). Reflection resolve still reuses neighboring primary rays. Indirect diffuse always traces at half resolution, filters with a screen bilateral before temporal accumulation, and always upsamples. Its history is the temporal result. Reflection classify clears skipped tiles, and one indirect dispatch covers both marches. Each remaining dispatch has its own profiler marker.
- Screen-space reflection and indirect diffuse no longer take a world-space maximum distance. Rays end at the near plane, the far plane or the screen edge. Hi-Z walks closest and furthest depth. Rough reflection tiles use a 2D march plus binary search. Trace-behind and toward-camera are one uniform flag. Indirect diffuse samples full-resolution previous color, keeps LDS compaction, and can select the 2D march with `SSGI_TRACE_LINEAR`. Intensity Scale reaches 10. The environment BRDF that weights a reflection is the approximation deferred shading uses.
- Per-pass parameters are GPU-RECORD constant buffers. A compute pass writes one record at record time (`WriteConstants`, returning an `RGConstantsHandle`) and binds it as a pass-local graph resource. Camera, shadow and light-loop constants are per-camera global uniforms written once per camera: `ViewUniform` (matrices, depth parameters, TAA jitter), `ShadowUniform` and `LightLoopUniform`. Compute shaders derive camera position, forward and projection kind from `ViewUniform`; passes no longer upload camera matrices, camera vectors, depth parameters (`ScreenSpaceDepthParams`) or jitter, and shadow passes no longer set shadow scalars as globals.
- Per-camera flow is `PrepareCamera`, `CullCamera` (returning `SceneCullingResults`), `RecordCamera`. Passes read per-camera inputs through `ViewContext`, which flattens the camera setup, the culling results and the `Render` call's `FrameContext` (scriptable render context, frame number, shadowmask mode), and Volume components from one `VolumeSnapshot` taken per camera; the atmosphere parameters are resolved and validated once per camera. The pipeline reads the asset's settings once at construction, so asset values written at run time no longer take effect: `InfinityRenderPipelineAsset` fields are private serialized fields (names unchanged) and the `renderScale` and `qualityVolumeProfile` setters are removed.
- Image history has one store and one validity rule (`HistoryCache.Read`). Temporal resolve and history reset have one writer each. Frame transactions of the seven owners register once and complete in one order.
- Light records read the culled transform, final color (linear color, temperature, intensity), range and spot angle from `VisibleLight`; only inner angle, shadow strength, shadow type and baking output come from the `Light`. Additional light data is resolved once per frame from the registry; adding or removing the component takes effect the next frame.
- Light cookie and reflection probe atlases compile under `INFINITY_LIGHT_COOKIES` and `INFINITY_REFLECTION_PROBES`, and SSGI ambient occlusion under `SSGI_AMBIENT_OCCLUSION`. The atlas or occlusion texture is bound only when the camera produced it; there are no stand-in textures.
- A camera without a directional light has no sun: the atmosphere's sun radiance is zero, so sky and sky irradiance are black instead of lit by a white stand-in sun.
- Optional pass inputs follow the camera's feature set, and a missing producer raises at record time through `QueryTexture` instead of skipping silently. Scene color is a role key, so post processing and debug view no longer probe three producers.
- Every buffer in the pool and render graph is a `GraphicsBuffer`; the `ComputeBuffer` path and bare-buffer overloads on `IComputeCommands` are removed.
- Diagnostics exist only in Editor and Development builds: capture (`ECaptureBuffer` flags parsed once per request, capture kernels in the `InfinityRenderPipelineCaptureShaders` Global Settings container) Debug View, a table from `EDebugView` to kernel and input keys, the Rendering Debugger panels, counters and pass timings, the mesh backend override and the SSR, SSGI and TAA debug kernels. A release player carries none of them. The Render Pipeline Wizard's Global settings Fix adds the missing capture container to an existing Global Settings asset.
- Local profiling of the render path reports no managed allocation per frame: a mesh pass is an index (`MeshPassId`) into the world's pass table.
- Inactive RTAO no longer initializes or rebuilds URT geometry while Mesh transforms move; the existing request/capability gates remain authoritative.
- Baked-lighting validation uses BlendProbes instead of creating the deprecated LPPV component.
- Mesh drawing pipeline. `MeshWorld`, one per render context, owns entity, element, section and material slot tables with generation-checked ids and one undo transaction per frame; poses are written outside transactions, dynamic poses by Burst jobs. The world builds one pass cache per entry of the pass table the pipeline hands it through `PipelineCapabilities` (the desktop `InfinityMeshPasses` has nine; `TestRenderPipeline` has depth and shadow), and the shadow caster pass is an entry of that table. Passes record with `CullMeshView`, `CreateMeshDrawList`, `UseMeshDrawList` and `SubmitMeshDrawList` through a render-graph extension, and the render graph no longer depends on the mesh pipeline.
- Mesh visibility is computed once per view on each side that reads it. A list draws one view, whose `MeshCullingContext` is a GPU record (planes, layer, scene and rendering-layer masks, LOD projection), and one pass. On the GPU the view's first nonempty list declares the view's producer, which tests every entity slot once for mask, LOD, frustum and occlusion and writes a packed word per entity (`1 | level << 8 | fade << 16`, 0 when culled) into a graph transient. On the CPU every view a live list reads is culled once by a Burst `MeshViewCullingJob` that writes the same word for every entity slot, without occlusion, into words the view registry pools. Every list, on either side, only filters its view's words by its pass's candidates and dither flag and compacts them; the CPU gather no longer tests eligibility, LOD or frustum, and its fade is the same 16-bit value the GPU reads. A view without a nonempty GPU list, such as an empty cascade, dispatches nothing, and a view without a live CPU list schedules no culling job. The CPU job, the GPU kernels (`MeshViewCulling`, `MeshViewCullingOccluded`, `MeshViewCullingOccludedHistory`) and their in-pass scope share the `MeshViewCulling` name. No visibility result outlives its graph; the persistent per-view visibility caches and frustum batches are gone.
- A mesh view carries its occluder, and its handle is its identity. A temporal camera with a valid Hi-Z history culls its depth view against the previous pyramid, draws depth, builds this frame's early pyramid, and culls the main view against it. The remainder of the depth view is derived from the depth and main views (`CullMeshViewRemainder(drawnView, currentView)`, same culling context and motion): it has no producer, and its depth list (`BuildDrawListRemainder`) leaves culled every entity the history view saw and draws the main view's visibility otherwise, so an instance draws at most once per view and pass and a two-stage camera culls two views, not three. A view holds one list per pass, and a second throws. Occlusion is skipped without a valid history.
- Mesh preparation is `ComputeMeshView` (in-pass `MeshViewCulling`) once per GPU view, then `ComputeMeshDrawList` (GPU) or `UploadMeshData` (CPU) per draw list. Those producers are not wrapped in the raster pass name. `MeshWorldStats.viewProductions` and the frame-tree export's `meshViews` count the view producers.
- Mesh recording is `CullMeshView` (`MeshViewDesc`: culling context, motion, occluder) then `CreateMeshDrawList(view, MeshPassId)`, `UseMeshDrawList` and `SubmitMeshDrawList`. GPU records use the same name in C# and HLSL. `BoundingBox`, `MinMaxBox`, `PlaneEquation` and `LightSourceShape` are the names that would otherwise collide.
- CPU direct culls each view in one Burst job, then gathers, sorts (State, FrontToBack with saturated key segments, BackToFront) and merges each list in Burst jobs and issues one instanced draw per run. GPU indirect runs one compute producer per view and one per draw list and issues one indirect draw per command and range in state order. Command batching and the CPU overflow fallback are removed.
- Translucent MeshComponents draw in the translucent depth pass (front to back) and the T0/T1/T2 passes (back to front), before the native renderer list of each pass. A pass's backend derives from its sort key: back-to-front order records on the CPU backend.
- Static MeshComponents no longer poll their transform every frame. Editor edits notify them through Undo and hierarchy events; scripts call `NotifyEntityChanged` after moving a static object.
- Mesh LOD: a `MeshAsset` holds a mesh per level with `LODGroup` lower-bound screen sizes and a fade width. Levels are selected with visibility, once per view on each side; opaque passes cross-fade with `INFINITY_LOD_DITHER` and translucent passes draw the selected level only. Ray tracing uses LOD 0.
- `MeshComponent` draws its `asset` (`MeshAsset`) instead of a Mesh, mobility is `mobility` (`EMeshMobility`, formerly `EStateType`), and `NotifyInstanceChanged` is `NotifyEntityChanged`. Loading never converts 0.4 data.
- Added Asset Mesh backend policy and temporary Debugger override without changing Auto capability selection.
- SSR/SSGI surface history stores exact depth and packed normals/age in RG32UInt; Metal diagnostics decode only on requested readback. SSGI uses LDS tile binning, one-dimensional compact-ray tracing, diagnostic-only RayHit and shared Trace/Spatial work storage.
- HDR reads current native state and supports the actual linear Rec.2020 float swapchain separately from PQ/scRGB. Output owns and restores automatic tonemapping.
- SSR keeps full-resolution Resolve/Temporal/Spatial and optional half-resolution Trace. SSGI removes ray-reuse Resolve: cosine tracing samples accepted previous-color mips directly, then uses working-resolution temporal/world-space spatial filtering and bilateral reconstruction. Obsolete SSGI ResolveSamples/ResolveRadius controls and their default-profile entries are removed; loading never rewrites user profiles.
- SSGI reconstruction uses the actual rotating quad sample positions and shortened odd-edge intervals. SSS diffusion parameters follow each material's profile index instead of a Volume-active override of profile zero.
- Previous-color effects are recorded before independent shadow rasterization, with their history copies after that window. Early visibility recovery and late dependent effects remain on Graphics; hardware overlap/performance requires separate platform evidence.
- Super Resolution writes unsharpened color and display-grid surface depth directly to pending history; sharpening stays display-only and the old sharpened-history copy pass is removed. Reset/offscreen history is rejected before sampling.
- Mesh motion history retains world-owned immutable per-entity transform/generation versions instead of per-camera matrix arrays and uploads; dirty-page patches and GPU copy/patch production preserve independent sparse-view history.
- RenderGraph resolves actual queue capability, tracks RAW/WAR/WAW and physical import aliases, and guards pooled reuse across recording references, specific submission batches, failures and CPU completion. Dirty entity columns use writable replacements; draw lists freeze their entity tables, and pool disposal waits for actual completion.
- Closed the current InfinityExample Metal warnings in Cookie channel selection, VSM/EVSM moments, cloud intersections/integration, probe lighting, receiver gradients, GTAO channel/pow domains and terrain matrix macros. Updated the LUT debug pragma and explicit cascade atlas indexing.
- Odd-extent AO and contact combinations, the production cookie channel and degenerate receiver gradients stay covered by the deferred GPU tests. Light-cluster tiles stay 16×16. Deferred shading is the raster pass above, not an 8×8 compute group. No GPU performance claim accompanies this diagnostic change.
- Metal shader helpers use explicitly defined result/output paths for screen-space surfaces, reprojection, depth, texture views, lighting, shadows and atmosphere, removing cross-compiler uninitialized-output diagnostics without changing rendering formulas.
- Mesh draw profiling uses RenderLoop.* / Shadows.*; each draw list has its own producer marker; RendererList wrapper scopes are removed, with native batching and shadow region labels preserved.
- Screen framebuffer textures separate logical view extents from retained physical capacity; shared graph/resource pools evict aged idle allocations above retention watermarks.
- TAA accumulates and sharpens in one tiled dispatch, writing unsharpened pending history directly.
- Raster post-combine can write the camera target directly; linear consumers retain an explicitly owned intermediate. Hardware-sRGB SDR UI can blend after direct output.
- ReactiveMask initialization uses the first transparent color attachment clear instead of a compute dispatch; non-TAA variants omit the MRT output.
- Editor depth upsampling is consumer-driven; cached shadow atlas copies use the canonical raster tile-copy path.
- Root task ledger retired; active work uses conversation tasks.
- Source layout: render passes live in `Runtime/Pipeline/Pass/<domain>/` and Volume components in
  `Runtime/Volume/<domain>/` (moved with their `.meta`; GUIDs, class names and namespaces are unchanged).
- `EFilmTonemapMode.Film` is renamed `ACES`. The serialized value is unchanged (1). Tonemapping is None or ACES only.
- The shader stripper now strips passes whose LightMode the pipeline never draws inside Infinity-tagged SubShaders.
- `ObjectFactory` adds `InfinityAdditionalCameraData` (with Undo) when a Camera is added, as it already did for Lights.
- `BuildMeshAssetFromPrefab` accepts a prefab whose LODGroup levels each hold one renderer at the root's transform, or a root MeshFilter + MeshRenderer with no other renderer. It reads the LODGroup's transition heights, keeps one level per LOD (no de-duplication) and rejects other prefabs with the reason.
- Separate native Unity renderer lighting/state from custom Mesh content. Custom Mesh removes Lightmap and CPU per-instance Probe attributes and retains shader world-space APV. Native Shadowmask decisions use visible Light baking output. This supersedes the earlier destroyed-lightmap-cache repair; no custom cache remains.
- Keep URT native/custom instances distinct and refresh native input independently of mesh world revisions; queued builds are shared across cameras and accepted only after successful frame submission. Pair entity registration with one unregister, give APV one explicit owner, and make Terrain sector rebuilding an explicit Editor operation.
- Target development refresh/capture tools by explicit project/process. Refresh invokes public AssetDatabase through Unity CLI, with no cross-session UI fallback; temporary native capture compiler caches are cleaned on exit.

### Added
- Global Illumination (RP Asset, Light Probe System): surfaces relit every frame from the current lights, the sky and their own bounces, read by every surface without a lightmap. Volumes are baked in the Editor; on hardware ray tracing the transport also follows moving geometry and pages without a bake are synthesized. See `Docs~/Manual/global-illumination.md`.
- Offline gates: `Tools/GlobalIllumination~` runs the engine-free core and baker tests, and `Tools/SemanticCheck~` compiles the package's C# without Unity.
- Local Shadow Atlas Height on the pipeline asset: the per-frame local shadow atlas may be rectangular (e.g., `8192 × 4096`). Tile tiers follow the shorter side. The default, `Same As Width`, keeps existing assets square and renders them unchanged. Width now offers 8192.
- The Scene view renders at the super-resolution render scale like Game cameras; gizmos and wireframe stay at display resolution.
- Per-light shadow distance: `InfinityAdditionalLightData.shadowDistance` (Light → Shadows, Lighting Explorer column). 0 follows the asset's Shadow Distance; a local light may set a shorter or longer one, and its shadow fades over the last 10% of it. Culling reaches the longest local distance in use.
- `InfinityPipeline/Surface` features: anisotropy, coating, sheen, screen-space or pre-integrated subsurface, thin transmission, a second specular lobe and iridescence, with presets Standard, Skin, Skin Pre-integrated, Cloth, Silk, Brushed Metal, Coated and Glass; `InfinityPipeline/LayeredSurface` (two to four layers, vertex color or mask, height blend) and `InfinityPipeline/Hair` (Fiber model).
- `InfinityMaterialGUI` (schema-driven, presets derived from keywords) and `InfinityTerrainLitGUI`.
- Pre-integrated skin table per diffusion profile (`Compute_ShadingLookup.compute`).
- Static checks `compositionsnapshot`, `sgparity` and `keywordguard`; composition snapshots under `Tests/Editor/ShaderComposition/Snapshots~`; GPU contracts for the shading tables and the Surface model's energy.
- Window/Infinity/Lighting/Clamp Light Channels In Open Scenes: keeps the four light channels of every mask in the open scenes, with Undo and without saving.
- Window/Infinity/Materials/Apply Surface Route State To Project Materials: applies pass enables and the GBuffer stencil reference from each routed material's route, with Undo and without saving.
- Debug views Surface Stencil, Diffuse Ratio, Mixed Light Visibility and Subsurface Profile; the Rendering Debugger counts mixed directional lights without baked visibility. Capture buffers `Sideband` and `SubsurfaceIrradiance`.
- Manual page [Passes and pipelines](Docs~/Manual/architecture.md) for code that writes a pass or a pipeline on `InfinityRenderPipelineBase`: the three contexts, the scene world, scene-color stages and the mesh view and draw-list flow.
- `InfinityRenderPipelineBase` owns the render context and the frame; a pipeline derives it, passes `PipelineCapabilities` (recorded features, required producers, async compute) and overrides `RecordCamera`. `InfinityRenderPipeline` is the desktop pipeline on it and `TestRenderPipeline` (EditMode tests) a depth-only second one. Required producers come from the capabilities instead of a static list, a feature the pipeline does not record reports that reason, and `static_check pipelinebase` keeps the base and the contexts free of the desktop pipeline and its passes.
- Stochastic screen-space reflections (Frostbite): tile classification into Hi-Z / linear / skip with indirect
  dispatch, half-resolution tracing, VNDF sampling with the blue-noise Sobol textures, ray-reuse resolve with
  filtered importance sampling, virtual-point temporal reprojection with per-pixel history age, optional a-trous pass,
  quality presets and four SSR debug views.
- Shared screen-space denoise library `Shaders/Library/ScreenSpaceDenoise/`.
- Light shapes in Unreal form on `InfinityAdditionalLightData` (directional sun angle; point sphere / line / tube; cone,
  pyramid and box spots; rect with barn doors; disk) with the native Light fields derived on edit, a lightmapper
  delegate that bakes the same shapes, per-light shadow filter selection and Maximum Distance culling with fade.
- Light record (`Shaders/Library/Lighting/LightRecord.hlsl`): no shape enum, shapes are flags plus parameters.
- Clustered light list: CPU depth sort, logarithmic z-bins and conservative tile rectangles, GPU tile bitmasks and
  one shared light loop (`Lighting/LightLoop.hlsl`) for Deferred, Forward, fog and clouds. Forward now uses the list
  instead of looping every local light. Contact shadows follow the sun record instead of record 0.
- Area light shading (`Lighting/LightShapes.hlsl`): Karis representative-point specular with energy normalization for
  sphere, line, tube, rect, disk and sun disk; Frostbite sphere / disk form factor, Karis line irradiance and the rect
  polygon form factor for diffuse. `CreateAreaLightsValidationScene` (Window/Infinity/Create Area Lights Fixture).
- Shadow settings on the RP Asset: cascade count 1–4, cascade blend width, shadow filter quality presets (Low..Ultra +
  Custom) with a read-only preset view and Copy Preset To Custom.
- Shadow filtering: GatherRed tent PCF (3×3 to 7×7, no comparison sampler) and PCSS (Vogel blocker search, penumbra
  from the light's source radius or sun angle), selected per light; cascades blend into the next cascade.
- Realtime shadows for pyramid and box spots (perspective / orthographic tiles) and rect / disk lights; line and tube
  lights use six cube faces like points. Local shadow frustums include a filter guard band.
- Shadow Update Mode per local light (EveryFrame, OnEnable, OnDemand + `RequestShadowMapRendering()`): cached tiles
  live in a persistent atlas (RP Asset Cached Shadow Atlas Width), are re-rendered only when stale and are copied into
  the frame atlas; slot state commits only with a submitted frame.
- Shadowmask mode: realtime shadows of Mixed Shadowmask lights draw dynamic casters only (static lightmapped casters
  come from the shadowmask), for native RendererList objects. Custom Mesh has no baked static casters and remains realtime. Distance Shadowmask is unchanged.
- Rendering Debugger → Debug View: Cascade / Local / Cached Shadow Atlas and Shadow Moments; Infinity Lighting panel
  counts cached shadow tiles and re-renders.
- Baked GI: Adaptive Probe Volumes (RP Asset Light Probe System, CoreRP streaming / scenarios, ProbeVolumesOptions in
  the default Volume profile) and Light Probe Proxy Volumes feed unlightmapped surfaces in Deferred and Forward, for
  native RendererList objects; custom Mesh samples APV in world space without per-object SH. Terrain receives lightmaps, Shadowmask and probes; Surface
  and TerrainLit get ShadowCaster and Meta passes. Unused APV variants are stripped from builds.
  Window/Infinity/Lighting/Use Atmosphere As Baking Sky makes the lightmapper's environment the pipeline's atmosphere.
- Light cookies and IES profiles: one mip-mapped atlas with buddy-allocated blocks, compute uploads (2D copy, cube
  to octahedral, mips), cookies on spot / pyramid / box / point / directional (tiled) lights and emitter textures on
  rect / disk lights, IES profiles by direction (Cube) or projected (2D spots); Deferred, Forward, fog and clouds share
  the evaluation. CoreRP's IES importer creates Infinity light prefabs. RP Asset: Cookie Atlas Resolution, Cookie Max
  Size. Debug View: Light Cookie Atlas.
- Contact shadows for local lights: up to 24 contact-enabled lights per camera trace toward their position into a
  per-pixel bit mask shared by Deferred and Forward; the sun keeps its own trace. Thickness is tested in linear view
  depth, ray starts are jittered, and the Contact Shadow Volume has quality presets and a separate sun step count.
- Reflection probes: baked, custom and realtime probes join the clustered list as a second index space (own z-bins
  and tile bitmasks) and blend front to back by importance and size, with box or sphere influence, blend distance and
  box projection; the sky fills the remaining weight. Deferred and Forward share the evaluation. Probe cubes are
  GGX-filtered into one cube-array atlas (RP Asset Reflection Probe Resolution, Max Reflection Probes) by
  `Compute_CubeFilter.compute`, which the sky prefilter now uses as well.
- SSGI rebuilt on the stochastic SSR core: tile classification (trace / skip) with indirect dispatch, half-resolution
  cosine-distributed rays traced with the Hi-Z walk, temporal accumulation with per-pixel history age and a
  world-space spatial filter; Quality presets on the Volume. Missed rays
  keep the baked, probe or sky indirect diffuse. SSR and SSGI share `ScreenSpaceTraceTiles.hlsl`.
- Shader Graph target "Infinity" with Lit, Unlit and Decal materials: Lit graphs render through every Surface pass
  (Deferred / Forward routes, translucent T0–T2, shadows, motion, lightmaps, probes, APV, decals, Meta) with Unreal-style
  Roughness, Specular Level and Occlusion blocks and a material GUI for routing.
- Render Pipeline Wizard (Window/Infinity/Render Pipeline Wizard) with Fix / Fix All: color space, graphics API, pipeline
  asset and quality levels, GlobalSettings, default Volume profile, SRP Batcher, mixed lighting mode, baking sky, light
  shape sync and realtime-only tube lights. Window/Infinity/Append Missing Default Volume Components.
- Frame Settings: RP Asset defaults for cameras and for reflection probe captures, per-camera overrides on the Camera
  inspector, and a Rendering Debugger list of the effective values and their source.
- Light Explorer tabs for Infinity lights, Infinity probe data and Volumes; Lighting window Environment section for the
  atmosphere and the baking sky.
- Light inspector sections with Additional Properties and Scene view handles for range, angles and every source shape;
  sphere-influence handle for reflection probes; decal box handle, UV scale / bias and angle fade; Help links to the
  documentation on assets and components.
- Rendering Debugger panels Infinity Material, Infinity Lighting, Infinity Screen Space, Volume (CoreRP) and Infinity
  Timings (per-pass GPU / CPU time); new debug views Metallic, Specular, Surface Stencil, Rendering Layers, Subsurface
  Profile, Light and Reflection Probe Complexity heat maps, Diffuse Ratio, Mixed Light Visibility, Reflection Probe
  Atlas and Contact Shadows. Scene view Draw Modes list every debug view per panel and apply to that Scene view only. Reflection
  probe captures and previews no longer render the active debug view.
- Render Graph Viewer (Window/Analysis/Infinity Render Graph Viewer): the last compiled graph per camera with passes,
  queues, culling, resource reads / writes and pool lifetimes; captured only while the window is open.
- Material Conversion Wizard (Window/Infinity) and Edit/Rendering/Materials converters from Built-in, URP and HDRP
  Lit / Unlit materials to Surface / Unlit. GameObject/Light/Infinity for every light shape,
  GameObject/Rendering/Infinity for volumes, decal projector, reflection probes and light probe group;
  Assets/Create/Shader Graph/Infinity graphs. The asset create menus moved from Create/InfinityRenderPipeline to
  Create/Rendering/Infinity.
- Validation fixture creators for shadows, cookies / IES, reflection probes, baked lighting and screen-space
  reflections / GI (Window/Infinity/Create … Fixture).
- Image regression (Window/Infinity/Image Regression): records or compares the DisplayColor of every validation fixture
  in Play mode against per-graphics-API baselines kept outside `Assets`.
- Documentation pages for shadows, baked lighting, screen-space effects, quality, Shader Graph, editor tools and the
  0.4 → 0.5 upgrade.
- VSM and EVSM shadow filters: a half-resolution moment atlas per shadow atlas, built only for the slices that need it,
  with a separable Gaussian blur and light-bleeding reduction (`Compute_ShadowMoment.compute`, `ShadowMoments.hlsl`).

### Removed
- The raw verification evidence under `Docs~/Record/Evidence` (421 captures, results, logs and archives, 198 MB). The reports stay, and the folder's README names the commit that holds the files.
- `InfinityLit.shader`, `InfinitySkin.shader`, `InfinityUnlit.shader`, `TerrainLit*.shader` and `TerrainLitInclude.hlsl`; `BSDF.hlsl`, `ShadingModel.hlsl`, `SurfaceLighting.hlsl`, `ImageBasedLighting.hlsl`, `IndirectComposition.hlsl`, `Lightmap.hlsl`, `GeometryColor.hlsl`, `GBufferOutput.hlsl`, `ForwardOutput.hlsl`, `NativeMotion.hlsl` and the InfinityLit/InfinitySkin material includes; the unused `BCCompress.hlsl` and `ETCCompress.hlsl`.
- The offline look-up table baker (`DrawSystemLUT.shader`, `M_SystemLUT.mat`, the `System_LUT` and `Prefilter` textures) and the orphaned `M_DefaultLit.mat` and `M_ShadowScatter.mat`.
- `InfinityLitGUI`, `InfinitySkinGUI` and the Apply Surface Route State menu; `_PixelDepthOffset`, `_ZTest` and `_ZWrite`, which never took effect.
- `ScreenSpaceSurfaceMetadata.hlsl`, `HistorySSRMeta` / `HistorySSGIMeta` `R32_UInt` metadata targets and `SSRMeta` / `SSGIMeta` capture buffers (`CaptureSurfaceMetadata`), `SurfaceMetadataTests` / `SurfaceMetadataContract`, `HistorySSGINarrow*` dual-stage SSGI buffers, and `PipelineKernels.ssgiOcclusion` (replaced by shared `HistoryDepthBuffer`, ping-ponged `HistoryGBufferB`, and `R8_UNorm` history age).
- Unused gamma conversion helpers in `GammaCorrectionCommon.hlsl`, including `LinearTo709Branchless` and `ApplyGammaCorrection`.
- GBuffer layouts (`EGBufferLayout`: HighPrecision96Bit, BestFitYCoCg64Bit), the BestFit LUT and its keyword, `ESceneColorFormat`, `EMotionVectorFormat`, `EIndirectLightingFormat`, `ESubsurfaceLightingMode` and the `D32F` and `D16` depth formats, with their asset fields. Re-save pipeline assets to drop the old keys.
- The `SurfaceMetadata`, `CustomData`, `BakedDiffuse`, `BakedShadowmask`, `IndirectDiffuse`, `IndirectSpecular`, `ScatterDiffuse`, `ScreenSpaceComposite` and `MotionMetadata` buffers, the TAA, super-resolution, temporal-color and GTAO depth histories, `ScreenSpaceCompositePass` and `Compute_ScreenSpaceComposite`, `Compute_BurleySubsurface`, `GraphicsUtility.FullScreenMesh` and `IRasterCommands.DrawMesh`.
- InfinityLit and Shader Graph subsurface properties (`_Subsurface`, `_SSSProfileIndex`, `_SSSThickness`); skin materials use the Skin preset of Surface.
- Debug views Shading Model, Baked Diffuse, Indirect Diffuse and Indirect Specular; capture buffers `SurfaceMetadata`, `CustomData`, `BakedDiffuse`, `BakedShadowmask`, `IndirectDiffuse`, `IndirectSpecular`, `ScatterDiffuse`, `SubsurfaceDiffuse`, `MotionMetadata`, `TAAHistoryDepth`, `TAADepth`, `SRDepth` and `TemporalColorDepth`.
- `RGScoper.MoveTexture` and `RGScoper.PublishTextureRole`; the `OpaqueSceneColorBuffer` and `ResolvedSceneColor` keys; `TranslucentFeatureUtility`.
- `RenderTaskQueue` (`AddTask`, `ClearTasks`) and the `RenderTask` delegate; the light, decal and terrain registries on `RenderContext` (`GetWorldLight`, `WorldDecalCount`, `Add/RemoveWorldTerrain`); the decal reconciliation that searched every loaded object on pipeline creation; `BaseComponent` (merged into `EntityComponent`).
- The MeshComponent migration menu and its hidden legacy fields (`meshAsset`, `movebility`, MeshAsset `target`). Migrate 0.4 projects at commit `6703ab8`.
- Rendering Debugger toggles that nothing consumed: Prefer Native Motion Vectors, Fuse TAA Sharpen, Show Temporal Overlay.
- One-off migration and diagnosis tools in `Editor/Tools/Validation` that had no entry point.
- The commented-out RTAO ray-tracing pass in InfinityLit, the unused `PreintegratedDGF_LUT` function, the RenderGraph
  GraphView stub and 21 orphan `.meta` files.
- Unused package dependencies `com.unity.addressables` and `com.unity.terrain-tools`.
- Screen Space Reflection parameters `NumRays`, `SpatialRadius`, `SpatialSample`, `BilateralSample`,
  `BilateralColorWeight`, `BilateralDepthWeight`, `BilateralNormalWeight`; `VarianceEstimator.hlsl` and the
  unreferenced `Compute_SpatialTemporalVarianceFilter.compute`.
- The z-binning compute (`Compute_ZBinningLightList`), the ZBin overflow counter and its capture path
  (`includeZBinOverflow`, counter readback).
- Asset field `enableDynamicBatch` and its Inspector toggle: Unity 6000.6 removed dynamic batching from `DrawingSettings`. The old key in an asset's YAML is ignored until the asset is saved.
- `MeshView` and its visibility products (`EMeshViewKind`, `EMeshVisibilityPhase`, persistent per-view visibility cache, frustum batches, culling and compaction dispatches); `MeshCullingContext` replaces them. The per-list build kernels `BuildDrawListOccluded` and `BuildDrawListOccludedHistory`, the remainder build kernel's own visibility tests and the `_DrawnCandidates` table; the `MeshViewCulling*` view kernels and the `BuildDrawList` list kernels replace them. The remainder view kernel `MeshViewCullingRemainder`: the remainder list derives its visibility from the history and main views.
- `MeshDrawListDesc`, `SetMeshMotion`, `RegisterMeshOccluder` and the per-context occluder and repeat registries with `FindRepeat` and `TryOccluder`; `MeshPassTable`, its interned presets and `IsMeshLightMode`; `MeshPassDesc.cpuBackend` and `passTag`; the value equality of `MeshCullingContext` and `MeshPassDesc`. `MeshDrawListRegistry` is now `MeshViewRegistry`.
- Shader properties and C# uploads for camera matrices, camera position vectors, `ScreenSpaceDepthParams`, per-pass jitter, `_ShadowDistance` and `_LocalShadowCount`; the SR_Jitter and SR_FrameIndex constants nothing read.
- Stand-in textures for absent optional inputs (white cookie atlas, empty probe atlas, depth as ambient occlusion).
- Screen Space Indirect Diffuse parameters `NumRays`, `SpatialRadius`, `SpatialSample`, `BilateralSample`,
  `BilateralColorWeight`, `BilateralDepthWeight`, `BilateralNormalWeight`; the SSGI moments and depth-normal
  histories; capture stages `SSGIRadiance` and `SSGISpatial` (now `SSGIRayHit`, `SSGITraceRadiance`, `SSGITemporal`).
- The `redundantparam` static check: a pass receives its dependencies in its constructor.

### Fixed
- A `MeshComponent` whose `Mobility` changed without moving kept its static or dynamic ray tracing mask and record until another structural change. A change of mobility now advances `structuralRevision`.
- Changing the `Mobility` of a `MeshComponent` that does not move, from a script, stopped every camera with "Transform revision advanced without dirty slot data" until some mesh moved, was added or was removed. Registering or unregistering a dynamic entity advanced `transformRevision` although no pose had changed; it no longer does. A component that moves and turns Static in one frame now keeps that move instead of the pose of the frame before.
- A failed GPU buffer allocation while mesh transforms grew left the current version marked up to date with its buffers already returned to the pool, so later frames read buffers the pool could hand out again. The version now changes only after every buffer is acquired, and the next frame retries.
- In Quality > Shadowmask mode, renderers marked Static Shadow Caster cast no shadow from Mixed local lights and from Mixed directional lights past the second, although those lights read no shadowmask. Only a light whose baked visibility is read now leaves them out of its realtime shadow map.
- `HiZ_Generation` bound nine UAVs, over the eight Unity allows a compute kernel on Direct3D 12 as well; the Hi-Z pyramid now generates three mips per dispatch (seven UAVs).
- Scene view Wireframe mode drew a black image with large gray triangles, and Shaded Wireframe missed the lines of `MeshComponent` entities. Unity's `GL.wireframe` rasterized every full-screen and shading draw as lines, and Unity's wire overlay sees only Renderers. The camera now renders filled, and the pipeline draws the wireframe itself from the frame's own opaque depth lists (`RasterSceneWireDepth`, `RasterSceneWireComposite`); Unity's wire overlay renderer list is no longer drawn.
- The shadow atlas debug views stretched a non-square atlas into a square (already the default 2:1 cached atlas); they now letterbox by the atlas aspect. The asset Inspector's shadow VRAM estimate counted the cascade atlas at a quarter of its 2 × 2 tile size.
- Ray-traced occlusion on the compute backend removes and moves instances whose handle is negative. The backend obfuscates handles, so in about half of all sessions no instance ever left the acceleration structure: destroyed objects and unloaded scenes kept occluding and moved objects stayed in place.
- Reimporting a model (ModelImporter) or a Mesh asset rebuilds its ray-tracing geometry. Tracking compared Mesh references and the backend caches BLAS by mesh EntityId, so an import that updates the Mesh in place could leave the pre-import triangles.
- DBuffer decals sampled depth they only attached read-only, so the graph merged `RasterDBuffer` into the depth prepass native group and, on tile-based GPUs, decals read the previous frame's depth and were clipped while the camera moved. The pass declares the depth sample with `ReadTexture` and forms its own group. Editor and checks builds reject any graph handle an executing pass binds without declaring it.
- Temporal reconstruction and auto exposure measured time with the global Editor tick (`Time.unscaledDeltaTime`), so an intermittently drawn view such as an occluded Scene view adapted and reprojected with the wrong interval. `cameraUniform.deltaTime` is now the realtime since that camera's last committed frame (`FrameContext.realtime`), and auto exposure reads it.
- Local shadows popped while the camera moved a few centimeters: the budget gave earlier lights full tiles and dropped later ones, the tier a light was given had no hysteresis, the Scene and Game cameras overwrote one shared tier history, and the cooldown counted frames (frozen in Edit mode). The budget now admits every candidate at the minimum tile before upgrading in priority order; tiers are kept per light and camera with a 0.25 s realtime cooldown; a light that holds a tile from that camera's previous allocation ranks 1.25× higher and waits 0.25 s after its tile changes before taking a larger one. Downgraded and dropped counts no longer double-count a light that failed to pack.
- A local light's shadow vanished at once when its range left Shadow Distance: culling used the light's nearest point while the shader faded by receiver depth, and volumetrics did not fade at all. The light's own fade over the last 10% of the distance is written to `LightRecord.misc.y` and fades the light's realtime shadow on surfaces and in volumetric fog and clouds.
- Shadow edges of the sun and local lights (PCF and PCSS) showed the normal map as wood-grain banding: the receiver-plane depth gradient used the normal-mapped shading normal. Shadow filters now use the geometric facet normal (`FacetNormalWS`): screen derivatives of the position in forward and translucent passes, the four depth neighbours in deferred shading. SSGI's `ReconstructMacroNormalWS` uses the same facet with a scale-invariant degeneracy test; its absolute threshold had sent surfaces within about 1.5–3 m of the camera back to the shading normal.
- Spots wider than 90° got blurry shadows: the wanted tile followed the cone's end-cap radius (`range · sin`), while the projection over a receiver at a fixed distance widens with `tan`, so a 120° cone asked for 1.41× too few texels per side. `ShadowAllocator.ProjectedExtent` keeps the end cap up to 90° and a fixed reference plane beyond.
- Scene view gizmos crawled along silhouettes with temporal anti-aliasing: the overlay depth point-sampled the jittered camera depth, and at native resolution it was the jittered depth itself. Whenever the depth is jittered or downscaled, `RasterEditorOverlayDepth` now redraws the opaque depth on the display grid with the unjittered view; `RasterUpscaleDepth` is removed.
- A replaced pipeline lost every light enabled before it existed (its light table was filled only by enable callbacks). A new scene world derives its tables from the component registries.
- Lightmap snapshots reject destroyed Unity texture wrappers and invalidate on Editor scene/open-close and Play transitions, restoring native color/direction/Shadowmask bindings without fetching a new array on stable frames. Runtime LightmapSettings edits retain the explicit notification contract.
- Close the approved remaining macOS Metal Editor acceptance: 625/625 Infinity-only tests, eight normal regressions
  with unchanged baselines, three independent fresh-RP first/stable probe checks and seven valid composite timing
  workloads. Retain historical transient causes as unknown and external SDK skips outside Infinity acceptance.
  Picture controls distinguish disabled planetary ground and the fixture marker shadow from rendering defects;
  no atmosphere algorithm fix or isolated-pass performance gain is claimed.
- Active decals recover their feature count after a render-pipeline instance is replaced: the new scene world derives its decal table from the component registry.
- LocalLights and Translucent fixture generators persist their authored Volume components as Profile subassets. Independent disk-import tests retain their original disabled feature gates and parameters.
- The geometry seam regression test reads the six canonical Geometry, Lighting and Shadow pass paths after the S17 folder move; all existence and forbidden-token assertions remain active.
- Image regression now supplies valid normal-frame dimensions/ROI, preserves original scene/selection state through
  Play reload and retires only its own capture before recovery. Explicit fixture creation and scoped paths avoid
  replacing existing scenes; the four early fixture generators share native dirty-asset save protection.
- Image comparison rejects non-finite pixels, invalid dimensions and extra raw bytes. Baselines validate encoding
  and SHA, commit through immutable payloads and atomic metadata, and retain prior valid data on commit failure.
  Missing cases, capture errors and persistence failures cannot produce a passing run.
- S15 Editor/Metal validation now records the actual generated-graph, native UI and normal-frame consumer boundaries.
  Only the 16 category attributes covering 20 exercised S15 test cases are retired; unrelated unverified tests remain
  marked. Historical transient black outputs and final Display differences remain documented observations.
- The Shadows validation fixture explicitly uses 3 cm contact thickness for its receivers 10-12 m from the camera.
  The 1 cm default was below their relative trace bias and could not demonstrate pebble grounding. Runtime defaults
  and the contact tracing algorithm are unchanged.
- Normal-frame capture now identifies a persistent imported resource with no current-frame writer as external
  provenance (for example, an OnDemand shadow cache hit). Unproduced graph-owned resources still fail; a current
  writer takes precedence over the import identity. Imports from `FTextureRef` preserve their authoritative descriptor.
  External capture evidence records an unknown production frame (-1) separately from its current recording frame.
- Sky GGX and reflection-probe array cubemaps now filter taps across face boundaries at each sampled mip instead of
  clamping each face independently. The shared path preserves atlas slices, intensity and roughness LOD; cube vertices
  use a symmetric three-face corner value. Sky prefilter input uses the same cross-face sampling.
- Validation liveness markers use the viewport's shorter dimension and a rotating-cube bound when explicitly
  created/placed. Their faces stay inside the corner and near/far planes instead of producing large clipped strips
  in front of the fixture camera. Loading an existing scene does not reposition its marker.
- Decals clear all DBuffer attachments to zero coverage, reconstruct sampled depth with the screen-oriented jittered inverse, and consume premultiplied attributes once. Clipped and uncovered pixels preserve receivers; fractional opacity and overlapping decals retain their intended color, normal and material response in native and Shader Graph paths. The GBuffer decal keyword is recorded per draw, keeping opposite camera overrides independent.
- Translucent fog, aerial perspective and refraction keywords are recorded immediately before each pass draws.
  Recording T2 no longer disables T0/T1 variants before graph execution; every pass explicitly clears absent features.
- Infinity camera additional data implements CoreRP's marker interface so the Rendering Debugger Volume camera selector includes enabled Game cameras and tracks disable/reenable without a separate registry.
- Forward contact shadows use an explicit shader variant shared by native and Shader Graph materials. The disabled variant no longer declares an unbound uint mask that Metal otherwise validates against Unity's incompatible default color texture.
- Render Graph Viewer draws pool lifetime bands only for graph-owned resources; imported resources retain read/write markers without implying pool allocation or release.
- Light Explorer's Lights tab shows native types and effective Infinity shapes read-only, including Tube, Pyramid and Box, instead of invoking Unity's legacy unsupported-type popups. Shape edits remain in the Light inspector's synchronization/Undo transaction. Rows whose native light was destroyed during scene close no longer dereference the stale target.
- Disk source-radius handles use an absolute radial slider so a disk with zero radius can be expanded, with the existing native-light synchronization and Undo transaction.
- Light Explorer binds Volume Global to CoreRP's serialized `m_IsGlobal` field, preventing a null-property exception that stopped the remaining Volume columns from drawing.
- Default Volume completion records a new component reference only after its Undo creation and subasset identity are established. Persistent Profile Undo/Redo preserves concrete component types, including CoreRP APV options.
- Material Conversion Wizard persists only materials it actually converted; Render Pipeline Wizard fixes no longer save unrelated dirty assets. Default-profile completion and mixed-lighting fixes persist their own edited asset when applicable.
- Lit and Lit Shader Graph inspectors expose Unity's explicit GI emission flags without inferring graph emission from `_EmissionColor`; newly generated fixture materials with nonzero emission enable baked emission instead of retaining `EmissiveIsBlack`.
- Validation fixtures can target an internal project-relative Assets directory while menus retain their default paths; saving explicitly targets fixture-owned assets and rejects unrelated dirty native assets before Unity SaveScene can implicitly save them.
- Material conversion tests compare the upgraded color exactly with an independent native Material setter/getter round trip; Unity does not preserve the input literal's float bits. Render Graph Viewer tests stop at their unique compiled-snapshot publication before any GPU pass, verify the sentinel and restore the prior debug session instead of submitting an empty render context.
- SSGI verification now distinguishes final post-TAA display evidence from raw GI/debug signals. Production-kernel regression coverage checks reset samples, configured temporal accumulation, premultiplied confidence, invalid history and spatial normalization without requiring an unrequested first-frame prefilter. No production filtering algorithm is changed.
- Camera culling requests reflection probes explicitly. Overwriting Unity's native culling options without `NeedsReflectionProbes` returned an empty visible-probe list, so the configured atlas and reflection consumers never received scene probes.
- Present GPU contract tests queue readback behind the tested draw and yield Editor updates instead of blocking Metal submission. The same three dimensions, five output policies, finite values, coverage/padding and transfer equations remain asserted; timeout retains resources until its callback drains.
- Reflection probe atlas versions include full Editor image hashes and sampling format/dimensions/mips; reimport may preserve identity and updateCount while changing the filtered result.
- Reflection probe uploads release unqueued reservations after a camera fails, allowing another camera to produce the same version in that frame. Queue acceptance invalidates overwritten committed contents so a later failed update cannot revive stale probe data; uncertain queue failures retain pending state for frame completion.
- Reflection probe layout tests ignore HLSL line/block comments before parsing the struct. Comment prose containing semicolons is not a GPU field; all field count, order, type and stride assertions remain enabled.
- Complete the default Volume registry with APV Options through the explicit current-schema asset save. Preserve existing effective component values, local IDs and references; the same bounded save materializes current defaults and retires inactive legacy SSR/SSGI fields. Editor load and script reload do not perform this save.
- GBuffer GPU contract tests queue their own readbacks with the dispatch and yield Editor updates instead of blocking on process-wide `WaitAllRequests`, which stalled the Metal full suite. The same color, silhouette, rendering-layer and normal assertions run through UnityTest; callback data is copied before expiry, and timed-out resources retire only after their callbacks drain. The menu uses the existing XML TestRunner for every case.
- Terrain supplies the basemap shader and generator Unity needs to collect its baked material. The base material samples the generated albedo in Meta and retains the Terrain raster passes.
- Baking sky outputs are keyed by the saved scene GUID so scenes with the same name do not share faces or materials. The explicit command saves only its output assets; all six faces are read before updating the durable texture, and resize keeps the existing object through `CopySerialized`. A failed refresh or mismatched scene material cancels the bake instead of continuing with stale faces.
- APV shader stripping queries the global `PROBE_VOLUMES_L1/L2` keywords used by the pipeline, rather than treating them as shader-local keywords. The default-profile test now distinguishes CoreRP sampling options from Infinity effect enable switches; the RP Asset still owns APV activation.
- Cookie and IES atlas versions compare full Editor image hashes and sampling format/dimensions/mips/channels as well as runtime updateCount. Reimporting a texture can preserve identity and updateCount; it now refreshes the atlas once instead of retaining stale decoded colors.
- A camera that fails after recording a cookie upload returns its unqueued reservation before the next camera. Shared textures still upload once, accepted production stays reusable, and a failed unqueued update preserves the previously committed contents while the new version is retried. Queue acceptance invalidates the overwritten committed version, preventing a later failed update from reviving stale contents.
- Normal-frame capture accepts the explicit ContactShadowSun (R8) and ContactShadowMask (R32 UInt) outputs. Captures keep integer mask bits, use the normal RenderGraph resource lifetime, and fail when a requested producer is absent; no contact feature or history setting is changed by capture.
- Deferred MeshComponent registration now checks its active state and component registration epoch. Disabling before
  the queued registration runs cannot resurrect an inactive mesh; re-enabling with changed Static/Dynamic mobility
  cannot leave duplicate dynamic membership.
- OnDemand local-shadow depth now retains its produced projection, decode, cube-face origin, source size and face
  topology until an explicit request. Complete queued groups are transactional with their depth; missing/mixed faces
  rebuild together, undersized caches draw the entire group normally, and an OnEnable pending overwrite cannot fall
  back to metadata for an already overwritten committed tile.
- PCSS receiver-plane correction uses the texel actually read by point sampling in both blocker search and filtering,
  preventing a sloped surface from shadowing itself. Local blocker search covers the emitter footprint projected from
  the shadow near plane to cover that emitter footprint within the configured search bound.
- VSM/EVSM Gaussian blur accumulates differences from the center moment. This preserves constant half-float moments
  and avoids the observed EVSM second-moment drift through a normalized blur.
- Shadow-filter presets keep moment blur at one texel and increase light-bleeding suppression from Low to Ultra.
  Previously higher presets widened the blur and weakened suppression, increasing VSM leakage between blocker depths.
  Both VSM and EVSM use these settings; Custom retains its authored blur and suppression values.
- VSM/EVSM visibility accounts for the half-float mean's representation error, including interpolation, fixing the
  reproduced quantization self-shadow cases while retaining occlusion for separate receivers behind the surface.
  The normal-frame sun EVSM comparison retains a reported single-half-step residual.
- Shadow allocation includes Shadow-pass MeshComponent members when no native renderer casts shadows. Directional splits
  use one light-space fit for both draw paths; local candidates test their actual guarded shadow frustums before
  consuming the atlas budget. Native culling indices remain compact when the camera near plane skips early cascades.
- Cached local shadow tiles use separate Raster depth-save/depth-restore passes. Depth-only region CopyTexture is unsupported and produced native errors on Metal; slot transactions and atlas formats are preserved. Actual GPU tile round-trip coverage includes nonzero offsets, neighbour sentinels and an independent color-copy oracle.
- Initialize the owned VolumeManager before registering Rendering Debugger panels. The CoreRP Volume panel added in S15 otherwise reads its component registry before initialization during a fresh script domain and aborts pipeline construction.
- Light-shape verification now checks independent diffuse/specular weights in the actual Deferred kernel with a nonzero specular input; the earlier mask-loop regression exercised diffuse only. The six controls share inputs, clear the emissive/output target between dispatches and preserve the original eight mask-count cases.
- CPU light-tile rectangles use the same compute projection convention as sampled-depth reconstruction, preserving
  upper/lower local-light coverage in Deferred, Forward and volumetrics.
- Clustered-light loop initialization now writes caller-owned integer state through `out`, including Forward,
  Deferred, contact-shadow, fog, cloud and complexity consumers. This avoids the incorrect integer state observed
  when returning the loop struct in the Unity 6000.6 Metal Deferred kernel; the tile/bin algorithm is unchanged.
- Normal-frame diagnostics can capture `DeferredLighting` before Forward/atmosphere and `LightTileMask` from the
  actual graph buffer with declared read ownership, using exact low-to-high uint bytes in RGBA32F channels.
- Cone spot lights square their angular window, matching the smooth inner/outer-cone attenuation used by CoreRP's
  punctual lighting. Surface, fog and cloud consumers share the corrected function; Point, Pyramid and Box support is unchanged.
- Authored Disk lights use an explicit native Rectangle culling carrier, retaining their Additional Disk shape and GI Disc emitter. Shape and mode-only edits retain native bake modes through Undo/Redo; opening/loading a native Disc does not convert it. The native carrier gizmo is rectangular and the Infinity shape handle is circular.
- Realtime light radiance linearizes the authored Unity color before applying color temperature and intensity, matching
  Unity's lightmapper extraction for gray and colored lights. The prior raw-color packing test now checks linear radiance;
  additional tests compare the installed Unity extraction with and without temperature, rather than assuming a pi factor.
- Light Inspector adoption of an existing native shape now owns an Undo entry. Pipeline disposal restores the previous
  lightmapper delegate while preserving a later replacement, including an older disposed pipeline in the owner chain.
- Normal-frame SSR capture exposes classification and history metadata without changing Debug View or history. Requested
  classification uses graph-owned lifetime through Transfer readback; ordinary frames retain pass-local classification.
- Volumetric clouds use the Atmospherical Profile planet radius and a consistent planet-centered shell for view and
  light rays. Cloud intervals exclude the inner cavity and planet, clip at opaque depth, and retain both visible grazing
  segments; layer rejection uses unclamped height. Sky depth no longer clips clouds at the camera far plane.
- S3 resource verification no longer assumes ordinary reload completes existing GlobalSettings or recommends whole-container Reset for one missing slot. Historical replay uses an explicit temporary binding and restoration; persistent upgrades must account for native fields absent from the current schema before saving.
- Inspector section foldouts allow nested serialized arrays, including Diffusion Profiles in Lighting & Shadows,
  and keep layout groups paired when selecting mixed Light types.
- Preview and Reflection camera uniforms now obey the camera policy when preparing jitter, including after successful history commits.
- Custom Mesh visibility retains the full Unity scene mask through the entity description, CPU/GPU culling, shadow views and cache identity; the mask is read when a component syncs, and Editor scene moves notify static components. Cached local shadows distinguish cameras with different scene masks.
- Pending-verification tests use NUnit's legal `Unverified_0_5` category. The former hyphenated name made NUnit
  reject tests as Failed:Invalid before execution; the rename preserves all pending markers and assertions.
- Shader stripping compares native `ShaderTagId` identities instead of case-sensitive names, preserving used
  native passes when Unity returns canonicalized tag spellings. Callback fixtures now select real single-pass
  shaders instead of changing a snippet name while still addressing an unrelated pass.
- The shared EditMode runner selects exact categories and all Example assemblies, checkpoints actual test identities
  and XML outcomes across script reloads, and reattaches without restarting the run. Missing or inconsistent evidence
  fails closed. Raw framework XML stays unchanged; any recovered checkpointed skips have a separate derived report.
- Completed test runs unregister their global callback even when Unity has already destroyed the API object;
  later runs cannot overwrite earlier XML or zero-match/failure results.
- Offline validation ignores hidden macOS metadata before parsing assets and ignores commented-out LightMode tags.
  Historical replay can report individually reviewed, SHA-bound missing evidence links as warnings; changed sources
  and unlisted broken links still fail. Real orphan metadata, duplicate GUIDs and unknown live LightModes still fail.
- Shadow casters project with `_ShadowCasterViewProj`, set per cascade or local face; they no longer read camera matrices, so the shadow passes do not overwrite and restore them.
- The InfinityLit Meta pass assigned to a read-only global (`unity_OneOverOutputBoost`).
- Forward lighting ignored contact shadows, and `g_SunRecordIndex` was never bound for Deferred, Forward and the
  volumetrics (only the contact pass set it).
- Volumetric fog and clouds filtered cascade shadows with twice the real texel size (they passed the per-cascade tile
  resolution as the atlas size). Deferred, Forward, fog and clouds now bind shadows through one `ShadowInputs`.
- Rect lights contributed no diffuse light: the polygon form factor was wound backwards and clamped to zero. Rect
  lights also applied the inverse-square falloff twice.
- Specular highlights were clamped to 1 (`saturate` on the BRDF); HDR highlights now keep their energy.
- Diffuse / Specular light weights were applied to the whole BRDF (diffuse weight) for punctual lights; each now scales
  its own term.
- RuntimeTextures: the three blue-noise Sobol textures (imported uncompressed, single channel).
- Reflection probe captures and preview cameras rendered the active Rendering Debugger view (a baked probe kept it).
- A release player recorded no frame: `ProfilingSampler.Get` returns null outside development builds, and adding a render-graph pass read the sampler's name, so the first recorded pass of each camera threw. Passes now take their name from the sampler only when it exists, and a null sampler opens and closes no profiling scope.
- Release player scripts did not compile: light shape code read `Light.areaSize`, `Light.shadowAngle` and `Light.lightmapBakeType`, which exist only in the Editor. A player now writes only `type` and `shapeRadius`, and renders the shape its `InfinityAdditionalLightData` stores.
- Ground-truth ambient occlusion produced zero in the pipeline, and deferred indirect lighting was multiplied by that zero. Its parameters are now one bound record (`OcclusionParameters`) and GTAO produces occlusion. Which step of the earlier per-member parameter path lost the values was not isolated.
- The atmosphere caches were reused after a change they depend on: the aerial-perspective volume after a camera turned in place or changed field of view, and every atmosphere table after the sun's illuminance changed or the sun was removed. The view key now includes the view direction and projection, and both keys include the sun illuminance.

## [0.4.0] - 2026-09-11

### Added
- `InfinityRenderPipelineGlobalSettings` with `IRenderPipelineResources` containers and `[ResourcePath]` for shaders, textures, and materials.
- Quality Volume profile on the RP Asset; project default Volume lives on GlobalSettings.
- `InfinityAdditionalCameraData` / `InfinityAdditionalLightData` with dedicated Camera and Light inspectors.
- Rendering Debugger panels for Rendering, Lighting, Mesh, and Temporal.
- Film tonemap `mode` (None / Film) and `IsActive()` gating for optional Volumes.
- Screen Space Overlay UI pass (`CreateUIOverlayRendererList`) on the display-linear color buffer before Present.
- GlobalSettings now uses the 17.6 `RenderPipelineGlobalSettings<TSettings, TPipeline>` order and owns resource containers through `settingsList`.
- `InfinityUnlit` plus optional default-material override slots on the RP Asset for Create-menu objects.
- RTAO Volume records UnifiedRayTracing visibility when the backend and accel are ready; otherwise it does not record (no HiZ stand-in).
- Shader stripper (`Editor/Material/`): `IPreprocessBuildWithReport` + Infinity `IPreprocessShaders` / `IPreprocessComputeShaders`. Strips shaders whose SubShaders are all tagged for another render pipeline (URP/HDRP package shaders). Infinity compute variants are counted, not stripped.
- `Documentation~/` getting-started set.

### Changed
- Package targets Unity 6000.6 and CoreRP / Shader Graph / VFX 17.6.
- Optional features gate on `VolumeComponent.IsActive()` (enable / intensity), not `overrideState`.
- SSS quality is Volume `numSamples` only; Diffusion Profiles own distance / albedo / radius.
- Shader properties `_NomralTexture` → `_NormalTexture` and `_PixelDepthOffsetVaule` → `_PixelDepthOffset`.
- Validation menus live under `Window/Infinity`.
- The separate OutputTransform compute pass is retired; transfer encoding happens in the final Present pass, which reads the display-linear `DisplayColorBuffer` (2026-09-13).
- The Screen Space Overlay UI list records only for Game cameras without a target texture; SceneView never draws it (2026-09-13).

### Removed
- Runtime shader, blit-material and debug fields on the RP Asset (these live in GlobalSettings resources).
- `CameraComponent` / `LightComponent` (GUID-preserving rename to additional-data types).
- `VolumeHasOverrides`, destructive `EnsureAsset`, Probe/Foliage stubs, placeholder RenderGraph window, random wizards.
- Hardware `.raytrace` RTAO path as the AO owner.
