# Pipeline Asset

The pipeline asset owns quality and scene-wide rendering settings. Runtime shaders stay on Global Settings. See [Global Settings](global-settings.md).

## 项目设置

Project Settings > Graphics > InfinityRP 展示 Graphics 默认管线、全局设置和资源。Quality > InfinityRP 展示每个质量级引用的资产及默认回退。这里编辑的是引用的同一个资产，多个等级共用时会一起变化。要更换引用，请进入 Unity 原生 Graphics 或 Quality 页。Inspector 与质量页共享相同的字段和依赖条件。

## Settings

The pipeline reads these values once when it is created. Edit them in the Inspector, which recreates the pipeline; a value written from script at run time has no effect.

- Temporal Reconstruction:
  - `Temporal Backend`: `None`, `Native`, `STP`, `FSR`, `SGSR`, `XeSS`, or `DLSS`. Backends without native platform support (`XeSS` / `DLSS` on macOS Metal) show an unsupported notice and fall back automatically (`FSR -> STP -> Native`).
  - `Reconstruction Mode`: `NativeAA` (`1.0x`) or `Upscaling` (quality-preset scaling for Game cameras and the Scene view). Single-mode backends such as `SGSR` lock effective mode to `Upscaling` in the Inspector without altering the saved asset value.
  - `Upscale Quality`: 5 fixed tiers (`UltraPerformance`, `Performance`, `Balanced`, `Quality`, `UltraQuality`). Active when `Upscaling` is active; the Inspector shows resolved `Effective Scale` and `Texture Mip Bias`.
  - `Output Sharpness`: display-only sharpening factor in `[0, 1]`.
- Opaque Color Path: the GBuffer, Scene Color, sideband and motion formats are fixed (128 bits of geometry color per pixel); the Inspector shows their status. Depth Stencil Format is `D24S8` or `D32FS8`; an unsupported choice falls back to the other with a platform-override status, and a device with neither, or without a required color format, cannot create the pipeline. Rendering Layers enables the four light channels on deferred surfaces.
- Optional `qualityVolumeProfile` passed to `VolumeManager.Initialize(default, quality)`.
- Shadows ([Shadows](shadows.md)), the light-probe system and Adaptive Probe Volumes ([Baked lighting](baked-gi.md)), reflection-probe resolution and slot count, the cookie atlas, frame settings for cameras and reflection-probe captures, output mode, and default materials.
- Clustered decal maps ([Decals](decals.md)): Map Resolution (power of two up to 2048, 0 disables the maps) and Map Slots (up to 256 distinct maps per frame in each of the base color, normal and mask arrays).
- `atmosphericalProfile`. Atmosphere is not a Volume. Scattering coefficients on the profile are stored per kilometer and converted to per meter when bound.
- Diffusion profiles for skin (screen-space scattering and the pre-integrated table), at most 15 (more blocks pipeline creation). Each profile sets scatter color, distance, surface albedo, maximum radius and thickness (the share of the diffuse that scatters). The Volume only enables the feature and sets the sample count.
- `meshBackendPolicy`: Auto, CPU direct, or GPU indirect. See [Mesh content](mesh.md).

Multiple assets can bind to Quality Settings. Switching pipelines recreates the render pipeline and `Dispose` restores `SupportedRenderingFeatures`, `Shader.globalRenderPipeline`, and the captured `GraphicsSettings` flags.
