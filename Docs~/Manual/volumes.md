# Volumes

Infinity Volume components declare `[SupportedOnRenderPipeline(typeof(InfinityRenderPipelineAsset))]`.

Optional features implement `IsActive()`. Screen-space reflection, screen-space indirect diffuse, horizon ambient occlusion, ray-traced ambient occlusion, volumetric fog, volumetric clouds, contact shadows and subsurface scattering each have an enable flag. Bloom, vignette and grain are active when intensity is greater than zero. Film tonemap is active when the mode is ACES. The supported modes are None and ACES.

`overrideState` marks a scene override. It does not turn a feature on, and it does not gate required exposure. The default profile contains every consumed component type. Window > Infinity > Developer Tools > Diagnostics > Validate Default Volume Profile checks that profile and does not rewrite a complete one. Window > Infinity > Setup & Conversion > Append Missing Default Volume Components adds absent types and keeps existing components, identities and values. Reset to packaged defaults is a confirmed action on the Global Settings default-profile drawer. It preserves subasset identities and unrelated components.

Atmosphere is not a Volume. It is an `AtmosphericalProfile` on the pipeline asset.

## Quality

Screen-space reflection, screen-space indirect diffuse, horizon ambient occlusion, ray-traced ambient occlusion, contact shadows, volumetric fog and volumetric clouds have a Quality parameter.

- Low, Medium, High and Ultra read a preset in `Runtime/Pipeline/Quality/QualityPresets.<Feature>.cs`. The inspector shows those values read-only. Copy Preset To Custom writes them onto the Volume.
- Custom, the default, uses the values on the Volume. Profiles authored before that control keep their values.

Intensity, radius, density, color and distance always come from the Volume. Passes read the resolved settings struct and do not branch on the quality level.

## Screen-space reflection

1. Classify each 8×8 trace tile by its smallest roughness. Tiles with no reflective deferred pixel are skipped. Tiles whose smoothest pixel is below Linear Roughness use the Hi-Z walk. The others use a 2D march plus Binary Search Steps. Forward-route pixels, and pixels rougher than Max Roughness, are not traced.
2. Trace Samples GGX visible-normal rays per trace pixel, from 1 to 4. The ray stops at the near plane, the far plane or the screen edge. Trace Behind keeps going after a surface. Toward Ray allows rays that travel toward the camera; otherwise those rays miss. Half Resolution traces one pixel of each 2×2 quad and rotates through the quad. BRDF Bias trims the lobe. Low and Medium use 1 ray. High and Ultra use 2.
3. Resolve at full resolution reads the trace sample records. It does not sample screen color. The center and every reused neighbor contribute all of their rays. Resolve Samples is that source count, including the center. High and Ultra use 16. Each record stores packed incident color, an octahedral direction, `R16_SFloat` hit distance (clamped `<= 60000`), source pdf, confidence and a flag (shaded hit, unshaded directional-occlusion hit, or miss). Resolve weights records by the receiver VNDF-to-source PDF ratio (capped) and Karis luma weighting, divided by that source's ray count. A miss keeps its direction and adds weight with zero confidence and zero occlusion. Confidence and directional occlusion fade smoothly across the upper tail of Max Roughness (`R8G8_UNorm`). Pixels smoother than Mirror Roughness keep one mirror ray. Adaptive Samples, off by default, replaces the fixed Samples count with a budget of one and a half rays per trace pixel.
4. Temporal accumulation samples the surface motion vector and the hit point, weighing history by `exp2(-10 * normalizedDist)` modulated by roughness, validating against shared `HistoryDepthBuffer` and `HistoryGBufferB`, and clipping in Karis-compressed `YCoCg` space. Radiance, shaded confidence, and directional occlusion accumulate temporally with IGN dithering into `R8G8_UNorm` so single-frame misses decay smoothly instead of zeroing history.
5. Variance-guided bilateral cleanup runs 0 to 3 passes (`Spatial Passes`, steps `1, 2, 4`) after a 3×3 compressed-luma spread (`R8_UNorm`) prefilter, bypassing mirrors and converged low-variance pixels without feeding back into temporal history.

The reflected color is the accepted unsharpened previous frame. Debug views show tile class, ray hit, and confidence / directional RO.

## Screen-space indirect diffuse

This component has no resolve-sample count and no resolve radius. **Denoise Mode** (`SVGF` default, or `TwoPhase`) is independent of `Quality`.

1. Trace Samples cosine-distributed rays per half-resolution work pixel, from 1 to 4, and average them with Karis weights. The march is the Hi-Z walk (`relativeThickness = 0.06`). Trace Behind and Toward Ray use the same meaning as reflections. Each hit samples `TemporalColorSource` (validated against `HistoryDepthBuffer`) with `RayConeMip`, strips any previous-frame excess artistic boost (`Intensity Scale > 1`) via reprojected `HistorySSGIRadiance` and surface diffuse reflectance so closed-loop bounces stay at `1×` physical energy, and applies a soft-knee firefly clamp while keeping surface `facing` decoupled from ray `hitConfidence`. The work grid is always half resolution and rotates through the 2×2 quad. Intensity Scale is 0 to 10 (applied only at final upsample). Low and Medium use 1 ray. High and Ultra use 2.
2. `SSGITemporal` reprojects against `HistoryDepthBuffer`, `HistoryGBufferB`, and motion vectors with Karis-compressed `YCoCg` neighborhood clipping (`maxNeighborY`), IGN-dithered `R8_UNorm` confidence, and second-moment compressed-luma temporal variance (`R8_UNorm`), with no per-effect age buffer.
3. Spatial denoising runs according to **Denoise Mode**:
   - **SVGF**: `SSGISpatial` runs 5 passes of variance-guided A-trous filtering (steps `1, 2, 4, 8, 16`), writing Pass 0 (`step = 1`) back to recurrent history and running Passes `1..4` in pass-local scratch (zero `HistorySSGINarrow*` allocation).
   - **TwoPhase**: `TemporalWide → SpatialWide (6.0 m) → TemporalNarrow → SpatialNarrow (3.0 m)` runs `SSGISpatialPoisson` using a 32-tap golden-angle Poisson disk on reconstructed macro tangent planes with optional `OcclusionBuffer` modulation and conditional `HistorySSGINarrow*` allocation.
4. Bilateral upsample always writes full resolution from the filtered result with relaxed normal (`pow(..., 4)`) and relative eye-depth weighting, including the shorter last interval on an odd edge, multiplying by `Intensity Scale`.

Missed rays add no radiance; that portion of the pixel keeps its baked or sky indirect diffuse. Invalid and off-screen history contribute nothing.

The gathered light carries physical multi-bounce feedback from the accepted previous color without reading the current frame's lighting buffer.

## Ambient and specular occlusion

**Screen Space Ambient Occlusion** 与 **Ray Traced Ambient Occlusion** 共用降噪，分别用地平线与射线估计可见性。Intensity 控制 Sky 漫反射回退与镜面遮蔽，GTAO Power 只控制前者。Lightmap、GI Field、APV、LPPV 和 Light Probes 不再乘屏幕 AO。材质 AO 与解析遮蔽仍独立生效。通过 Infinity Rendering Debugger 的 AO 和 Specular Visibility 查看两项结果。白色表示可见，黑色表示遮挡。SO 统一衰减由天空、探针、Raster Reflection Volume 和 SSR 合成的间接镜面光。SSGI 命中的光照保持原值。
