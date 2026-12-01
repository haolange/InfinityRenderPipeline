# Volumes

Infinity Volume components declare `[SupportedOnRenderPipeline(typeof(InfinityRenderPipelineAsset))]`.

Optional features implement `IsActive()`. Screen-space reflection, screen-space indirect diffuse, horizon ambient occlusion, ray-traced ambient occlusion, volumetric fog, volumetric clouds, contact shadows and subsurface scattering each have an enable flag. Bloom, vignette and grain are active when intensity is greater than zero. Film tonemap is active when the mode is ACES. The supported modes are None and ACES.

`overrideState` marks a scene override. It does not turn a feature on, and it does not gate required exposure. The default profile contains every consumed component type. Window > Infinity > Validate Default Volume Profile checks that profile and does not rewrite a complete one. Window > Infinity > Append Missing Default Volume Components adds absent types and keeps existing components, identities and values. Reset to packaged defaults is a confirmed action on the Global Settings default-profile drawer. It preserves subasset identities and unrelated components.

Atmosphere is not a Volume. It is an `AtmosphericalProfile` on the pipeline asset.

## Quality

Screen-space reflection, screen-space indirect diffuse, horizon ambient occlusion, ray-traced ambient occlusion, contact shadows, volumetric fog and volumetric clouds have a Quality parameter.

- Low, Medium, High and Ultra read a preset in `Runtime/Pipeline/Quality/QualityPresets.<Feature>.cs`. The inspector shows those values read-only. Copy Preset To Custom writes them onto the Volume.
- Custom, the default, uses the values on the Volume. Profiles authored before that control keep their values.

Intensity, radius, density, color and distance always come from the Volume. Passes read the resolved settings struct and do not branch on the quality level.

## Screen-space reflection

1. Classify each 8×8 trace tile by its smallest roughness. Tiles with no reflective deferred pixel are skipped. Tiles whose smoothest pixel is below Linear Roughness use the Hi-Z walk. The others use a 2D march plus Binary Search Steps. Forward-route pixels, and pixels rougher than Max Roughness, are not traced.
2. Trace Samples GGX visible-normal rays per trace pixel, from 1 to 4. The ray stops at the near plane, the far plane or the screen edge. Trace Behind keeps going after a surface. Toward Ray allows rays that travel toward the camera; otherwise those rays miss. Half Resolution traces one pixel of each 2×2 quad and rotates through the quad. BRDF Bias trims the lobe. Low and Medium use 1 ray. High and Ultra use 2.
3. Resolve at full resolution reads the trace sample records. It does not sample screen color. The center and every reused neighbor contribute all of their rays. Resolve Samples is that source count, including the center. High and Ultra use 16. Each record stores packed incident color, an octahedral direction, `R16_SFloat` hit distance (clamped `<= 60000`), source pdf, confidence and a flag. Resolve weights a hit by the receiver lobe times cosine, divided by the source pdf and by that source's ray count. A miss keeps its direction and adds weight with zero confidence. No accepted weight leaves the environment term in place. Pixels smoother than Mirror Roughness keep one mirror ray. Adaptive Samples, off by default, replaces the fixed Samples count with a budget of one and a half rays per trace pixel.
4. Temporal accumulation samples the surface motion vector and the hit point, weighing history by `exp2(-10 * normalizedDist)` modulated by roughness, validating against shared `HistoryDepthBuffer` and `HistoryGBufferB`, and clipping in Reinhard luma-compressed space. Both radiance and confidence accumulate temporally so single-frame misses decay confidence smoothly instead of zeroing history. Age is tracked in `R8_UNorm` (`0..64` exact).
5. Variance-guided bilateral cleanup runs 0 to 3 passes (`Spatial Passes`, steps `1, 2, 4`) after a 3×3 variance prefilter, bypassing mirrors and converged low-variance pixels without feeding back into temporal history.

The reflected color is the accepted unsharpened previous frame. Debug views show tile class, ray hit, confidence and history age.

## Screen-space indirect diffuse

This component has no resolve-sample count and no resolve radius.

1. Trace Samples cosine-distributed rays per half-resolution work pixel, from 1 to 4, and average them. The march is the Hi-Z walk (`relativeThickness = 0.06`). Trace Behind and Toward Ray use the same meaning as reflections. Each hit samples `TemporalColorSource` (validated against `HistoryDepthBuffer`) with `RayConeMip` and applies a soft-knee firefly clamp while keeping surface `facing` decoupled from ray `hitConfidence`. The work grid is always half resolution and rotates through the 2×2 quad. Intensity Scale is 0 to 10. Low and Medium use 1 ray. High and Ultra use 2.
2. `SSGITemporal` reprojects against `HistoryDepthBuffer`, `HistoryGBufferB`, and motion vectors with Reinhard-luma neighborhood clipping, neighborhood-clamped confidence on miss, `R8_UNorm` history age, and `R16_SFloat` temporal variance.
3. `SSGISpatial` runs 3 passes of SVGF variance-guided A-trous spatial filtering (steps `1, 2, 4`) into pass-local scratch, keeping temporal history clean.
4. Bilateral upsample always writes full resolution from the filtered result with relaxed normal (`pow(..., 4)`) and relative eye-depth weighting, including the shorter last interval on an odd edge.

Missed rays add no radiance; that portion of the pixel keeps its baked or sky indirect diffuse (`IndirectIrradiance`). Invalid and off-screen history contribute nothing.

The gathered light is one bounce from the accepted previous color. It does not read the current frame's lighting buffer.

## Ambient and specular occlusion

Both **Screen Space Ambient Occlusion** and **Ray Traced Ambient Occlusion** expose **Specular Occlusion Mode** (default `None`), controlling how indirect AO attenuates environment specular reflections (screen-space reflections replaced via `ReplaceEnvironmentSpecular` are never re-occluded):

- **None** (default): environment specular stays un-occluded (`1.0`).
- **RoughnessAware**: zero-VRAM Lagarde roughness-aware specular occlusion from diffuse AO and `NdotV`.
- **BentNormal**: directional cone-cone overlap against a full-resolution world-space octahedral `R8G8_UNorm` `BentNormalBuffer` (falls back to `RoughnessAware` when `R8G8_UNorm` lacks `LoadStore | Sample` support).
