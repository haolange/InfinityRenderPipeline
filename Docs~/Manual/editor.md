# Editor

Editor windows and inspectors use Unity IMGUI and `EditorStyles`, except the default Volume drawer on Global Settings, which is UI Toolkit hosting the Volume editor. Colors in the Render Graph Viewer are local to that window. The package does not ship a visual theme, type ramp or component library.

Assigning an Infinity pipeline asset selects the camera, light and Volume Profile inspectors below. Mesh, decal, atmosphere, diffusion and the pipeline asset inspectors are not gated on that assignment. Composed material inspectors follow the material shader.

## Windows

| Tool | Menu | Behavior |
|---|---|---|
| Render Pipeline Wizard | Window > Infinity > Render Pipeline Wizard | Checks color space, graphics API, pipeline assignment, Global Settings, the default Volume profile, the SRP Batcher, mixed lighting, the baking sky, lights without Infinity Light Data, realtime-only tube and line lights, registered wind zones, wind materials with an invalid Max Displacement (correct them yourself), statically batched wind surfaces, and convertible materials. Fix and Fix All are explicit. |
| Validate Default Volume Profile | Window > Infinity > Validate Default Volume Profile | Checks the Global Settings profile. A complete profile is left unchanged. An incomplete profile fails the check. |
| Append missing Volume components | Window > Infinity > Append Missing Default Volume Components | Adds absent default-profile components. Existing components, identities and values stay. |
| Material Conversion Wizard | Window > Infinity > Material Conversion Wizard | Converts checked Built-in, URP and HDRP materials in place. See [Materials](materials.md). |
| Frame Settings | Pipeline asset, and Camera > Custom Frame Settings | Decals, ambient occlusion, ray-traced ambient occlusion, contact shadows, screen-space reflection, screen-space indirect diffuse, volumetric fog, volumetric clouds, reflection probes, light cookies. The debugger shows the effective value and its source. |
| Light Explorer | Window > Rendering > Light Explorer | Adds Infinity Lights and Infinity Probes beside Unity's lights, probes, volumes and static emissives. Infinity light columns show the native type and the analytic shape, read-only. |
| Lighting Environment | Window > Rendering > Lighting > Environment | Realtime and baked environment, atmosphere profile, baking sky, ambient and reflection intensity. |
| Use Atmosphere As Baking Sky | Window > Infinity > Lighting > Use Atmosphere As Baking Sky | Writes the baking-sky assets for the saved scene. See [Baked lighting](baked-gi.md). |
| Clamp light channels | Window > Infinity > Lighting > Clamp Light Channels In Open Scenes | Keeps the four light channels of every mask in the open scenes, with Undo; warns about each mask left empty. Does not save. See [Lights](lights.md). |
| View Generated Shader | Assets > Infinity > View Generated Shader | Writes the generated ShaderLab of the selected `.infinityshader` to `Temp/InfinityShaderComposition/` and opens it. See [Shader authoring](shader-authoring.md). |
| Write Composition Snapshots | Infinity > Shaders > Write Composition Snapshots | Rewrites the package's composition snapshots from the current compiler. |
| Shader Graph validation graphs | Infinity > Shaders > Create Shader Graph Validation Graphs | Writes one Lit, Unlit and Decal graph with every block into a new `InfinityShaderGraphValidation` folder under the selected `Assets` folder (never over an existing graph), imports them and logs each graph's shader compiler message count. |
| Rendering Debugger | Window > Analysis > Rendering Debugger | See [Rendering Debugger](rendering-debugger.md). |
| Render Graph Viewer | Window > Analysis > Infinity Render Graph Viewer | See below. |
| Validation fixtures | Window > Infinity > Create … Fixture | Scenes for lights, shadows, cookies, probes, baked lighting, screen space, decals, translucency, temporal effects, output, volumes and UI. |
| Image regression | Window > Infinity > Image Regression | Record Baselines and Run Comparison on fixture cameras in Play mode. Baselines live in `ImageBaselines/<graphics API>/` next to `Assets`. Each run writes its report to a new folder under `intermediate/image-regression/`, also next to `Assets`. |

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
| Pipeline asset | Rendering, Lighting & Shadows (including interactive 1–4 Cascade Split ratio bar, power-of-two resolution popups, shadow-filter quality, and VRAM budget readouts), Reflection, Decal (Clustered Decal Maps: Map Resolution, Map Slots, VRAM readout), Post-processing & Output, Frame Settings (Cameras and Reflection Probe Captures), Default Materials. Runtime shaders resolve from Global Settings |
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

Window > Analysis > Infinity Render Graph Viewer shows the last compiled graph for each camera while the window is open. The window title is Render Graph Viewer. The toolbar selects a graph snapshot, then Pause, Culled, Imported, Unused, a name filter, Copy and Clear.

The summary line shows the frame, pass count, culled count, async count, segment count, resource count and the peak bytes of graph resources live at one pass, in kibibytes.

Columns are passes in record order. A header is blue on the graphics queue, orange on async compute, and gray when the pass is culled. The tooltip names the pass, its type, queue, cull state, submission segment, and native-pass group and subpass when the pass was merged. Rows are resources. An imported resource has a dot. A cell is green for a read, red for a write, and yellow for both. A blue band is the pooled lifetime from the allocating pass to the releasing pass.

Selecting a pass shows type, queue, segment, native pass, cull reason or the reason culling is disabled, plus waits, signals, reads, writes, allocations and releases. Selecting a resource shows kind, imported or pooled, size, physical slot, first and last use, allocating pass, releasing pass, writers and readers.
