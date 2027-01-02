# Editor

视口调试、Rendering Debugger、Render Graph Viewer、管线设置和 Pipeline Asset Inspector 使用 Unity UI Toolkit。图形由画布绘制，常规设置绑定 SerializedObject。其余工具沿用各自的 Unity 编辑器。

Assigning an Infinity pipeline asset selects the camera, light and Volume Profile inspectors below. Mesh, decal, atmosphere, diffusion and the pipeline asset inspectors are not gated on that assignment. Composed material inspectors follow the material shader.

窗口从 Window > Analysis 进入。Window > Infinity 按管线设置、项目配置与转换、光照烘焙和开发工具分组。

## Windows

| Tool | Menu | Behavior |
|---|---|---|
| Render Pipeline Wizard | Window > Infinity > Setup & Conversion > Render Pipeline Wizard | Checks color space, graphics API, pipeline assignment, Global Settings, the default Volume profile, the SRP Batcher, mixed lighting, the baking sky, lights without Infinity Light Data, realtime-only tube and line lights, registered wind zones, wind materials with an invalid Max Displacement (correct them yourself), statically batched wind surfaces, and convertible materials. Fix and Fix All are explicit. |
| Validate Default Volume Profile | Window > Infinity > Developer Tools > Diagnostics > Validate Default Volume Profile | Checks the Global Settings profile. A complete profile is left unchanged. An incomplete profile fails the check. |
| Append missing Volume components | Window > Infinity > Setup & Conversion > Append Missing Default Volume Components | Adds absent default-profile components. Existing components, identities and values stay. |
| Material Conversion Wizard | Window > Infinity > Setup & Conversion > Material Conversion Wizard | Converts checked Built-in, URP and HDRP materials in place. See [Materials](materials.md). |
| Frame Settings | Pipeline asset, and Camera > Custom Frame Settings | Decals, ambient occlusion, ray-traced ambient occlusion, contact shadows, screen-space reflection, screen-space indirect diffuse, volumetric fog, volumetric clouds, reflection probes, light cookies. The debugger shows the effective value and its source. |
| Light Explorer | Window > Rendering > Light Explorer | Adds Infinity Lights and Infinity Probes beside Unity's lights, probes, volumes and static emissives. Infinity light columns show the native type and the analytic shape, read-only. |
| Lighting Environment | Window > Rendering > Lighting > Environment | Realtime and baked environment, atmosphere profile, baking sky, ambient and reflection intensity. |
| Use Atmosphere As Baking Sky | Window > Infinity > Lighting & Baking > Use Atmosphere As Baking Sky | Writes the baking-sky assets for the saved scene. See [Baked lighting](baked-gi.md). |
| Clamp light channels | Window > Infinity > Lighting & Baking > Clamp Light Channels In Open Scenes | Keeps the four light channels of every mask in the open scenes, with Undo; warns about each mask left empty. Does not save. See [Lights](lights.md). |
| View Generated Shader | Assets > Infinity > View Generated Shader | Writes the generated ShaderLab of the selected `.infinityshader` to `Temp/InfinityShaderComposition/` and opens it. See [Shader authoring](shader-authoring.md). |
| Write Composition Snapshots | Window > Infinity > Developer Tools > Shaders > Write Composition Snapshots | Rewrites the package's composition snapshots from the current compiler. |
| Shader Graph validation graphs | Window > Infinity > Developer Tools > Shaders > Create Shader Graph Validation Graphs | Writes one Lit, Unlit and Decal graph with every block into a new `InfinityShaderGraphValidation` folder under the selected `Assets` folder (never over an existing graph), imports them and logs each graph's shader compiler message count. |
| Rendering Debugger | Window > Analysis > Infinity Rendering Debugger | See [Rendering Debugger](rendering-debugger.md). |
| Render Graph Viewer | Window > Analysis > Infinity Render Graph Viewer | See below. |
| Validation fixtures | Window > Infinity > Developer Tools > Fixtures > Create | Scenes for lights, shadows, cookies, probes, baked lighting, screen space, decals, translucency, temporal effects, output, volumes and UI. |
| Image regression | Window > Infinity > Developer Tools > Image Regression | Record Baselines and Run Comparison on fixture cameras in Play mode. Baselines live in `ImageBaselines/<graphics API>/` next to `Assets`. Each run writes its report to a new folder under `intermediate/image-regression/`, also next to `Assets`. |

Create menus are GameObject > Light > Infinity, GameObject > Rendering > Infinity (volumes, decal projector, reflection probes, light probe group, directional and spherical wind zones), GameObject > 3D Object > Infinity > MeshEntity, Assets > Create > Rendering > Infinity, and Assets > Create > Shader Graph > Infinity.

Custom terrain sectors are rebuilt from Terrain Component > Rebuild Sector From Unity Terrain. The action supports Undo and multi-object editing. Saving a scene does not rebuild sectors. Disabling the component releases runtime storage and keeps the authored sectors.

The command-line adapter under `Editor/Cli` is compiled only with `INFINITY_UNITY_CLI`. It has no menu. Commands do not save assets.

## Inspectors

| Object | Sections |
|---|---|
| Camera | Projection, Rendering, Environment (Volume Mask, Volume Trigger, Super Resolution), Frame Settings, Output |
| Light | Emitter, Distribution, Emission, Baking, Cookie & IES, Shadows, Volumetric, Layers & Distance. Scene handles edit range, spot/pyramid/disk-cone angles, box beam bounds, tube length/radius, and rect dimensions/barn doors |
| Mesh | State (Mobility), Mesh (Mesh Asset, Materials; with no asset, Create MeshAsset from Mesh), Lighting, Rendering. Assigning a Mesh Asset copies its materials once |
| Decal | General (Draw Order, Execution Mode, Size; a clustered decal whose material is not `InfinityPipeline/Decal` shows an error), Projection |
| Volume Profile | The Core RP component list |
| Pipeline asset | [管线设置](pipeline-asset.md)、[级联分割](shadows.md) 与 Frame Settings。支持分区搜索。 |
| Atmospherical Profile | Planet, Scatter, Quality. Reset to Earth restores the packaged physical range |
| Diffusion Profile | Scatter (color, distance, surface albedo, maximum radius, thickness), plus the index of this profile on the pipeline asset |
| Composed surfaces (Surface, LayeredSurface, Hair, Unlit) | Preset, Surface Options, the shader's other groups (Base or Layers, Translucency), Features with one group per enabled feature, Baked Emission when the shader has emission, render queue and GPU Instancing. The Subsurface group warns about a profile index outside the list or on an empty slot |
| Terrain material | Height Blend (with Height Transition), Instanced Per-pixel Normal, render queue and GPU Instancing. Normal and mask keywords follow the terrain's layers |
| Shader Graph Lit | Surface Options, Advanced / Render State |
| Decal material (`InfinityPipeline/Decal`, Shader Graph Decal) | Decal Options (Target, Replace Normal on the GBuffer target), then Surface Inputs and Affect, or a graph's inputs; render queue and GPU Instancing. An edit applies the texture keywords and the target's pass enables |
| Terrain | General, and Rebuild Sector From Unity Terrain |
| Additional reflection-probe data | Influence, Sphere Radius when the influence is a sphere, and Maximum Draw Distance / Fade |
| Raster Reflection Volume | Source (Cubemap, Intensity), Influence (Shape, Blend Distance, Draw Order), Projection (Proxy, extents or radius, Custom Capture Origin); warns about a non-cube texture or a material without `RasterReflectionPass`. The Scene view draws the influence, fade band and projection proxy, with handles for the proxy and the capture origin |
| Additional Wind Zone Data | Gust Wavelength, and which WindZone settings the wind reads. The Scene view draws the gust fronts of a directional zone |
| Sky Light | Source Mode (`Atmosphere` or `Cubemap`), rotation, linear tint, diffuse/specular intensity, optional cubemap sky background with preserved Aerial Perspective, and priority |

Edit all light settings in the Light inspector. Additional Light Data keeps its component header and leaves its expanded Inspector body empty. In Emission, the Color swatch and physical Intensity share one row with the supported photometric unit selector on the right (stacking cleanly on narrow inspectors); Lux display on non-box local lights exposes Lux At Distance, and Intensity Edit Mode chooses how shape or angle edits rescale canonical intensity. Turn on Use Temperature to combine the swatch with a color-temperature tint, drag the gradient bar, or enter a Kelvin value on its right. Continuous drags coalesce within one hotControl Undo group until mouse release or an intervening Undo group; switching a Mixed/Baked light to a Realtime-only combination (Line, Tube, Disk + Cone) prompts before applying both changes atomically.

Camera Rendering explains that MSAA, the built-in HDR toggle and command-buffer injection are not Infinity features. Custom Frame Settings must be enabled before the per-feature overrides appear.

## Render Graph Viewer

通过 **Window > Analysis > Infinity Render Graph Viewer** 打开，或从调试器跳到目标相机。打开窗口才采集。选择对应的帧流与 Scope，Pause 固定当前快照，Resume 继续，Capture 等待下一份快照后暂停，Copy 复制编译结果，Clear 清空缓存。

- **Nodes** 由上到下读执行序号。Overview 合并连续工作，展开到 Passes 看每项执行，再到 Resources 检查读写。Frame 与各相机 Scope 可以分别折叠。分开的 Graphics 与 Async Compute 轨道表达依赖允许的并行关系，虚线标注真实等待。图上距离不表示 GPU 时间。
- **Matrix** 中列是 Pass，行是逻辑资源。颜色区分读、写、读写和生命周期。录制序与执行序可切换。选择单元格，在右侧查看创建、最后使用、释放、原生附件及依赖。
- 双视图共享选择。按名称搜索，用过滤菜单缩小范围，拖动画布平移，Alt 加滚轮缩放，F 适配整帧，方向键逐项定位。左右栏可以收起。
- 多台相机可能使用同名且同规格的不同资源。跨 Scope 共享以这份快照的逻辑 ID 为准。相同展示规格和相同导入目标分别列出。不要用规格、显示名或相邻寿命推断物理内存复用。峰值为图内估算值。
