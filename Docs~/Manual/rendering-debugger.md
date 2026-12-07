# Rendering Debugger

Window > Analysis > Rendering Debugger is Unity's window. Infinity registers these panels when the pipeline is active.

| Panel | Contents |
|---|---|
| Infinity Rendering | Debug View for the whole `EDebugView` enumeration, the Rendering subset, Frame Features of the last camera, Frame Settings of the last camera |
| Infinity Material | Material views: albedo, normal, roughness, metallic, specular, surface stencil, rendering layers, subsurface profile. Surface stencil reads the stencil admission bits: gray deferred, orange screen-space subsurface, blue other forward, black empty, with object motion tinted green. Bits 3–7 are user bits and are not painted as pipeline admission. Rendering layers shows the sideband's four light channels; subsurface profile its profile 1..15 as a heat color |
| Infinity Lighting | Lighting views (Diffuse Ratio, Mixed Light Visibility and the atlas and complexity views), Reflection Probe Index, Complexity Range, Volume selection, and the last camera's directional, local, probe, invalid-shape, distance-culled, local atlas occupancy/tier/budget, cached-shadow render/eviction/relocation, ray-tracing and mixed-lights-without-baked-visibility counts |
| Infinity Screen Space | Ambient occlusion, reflection, indirect diffuse, and the reflection tile, ray and confidence/RO views |
| Volume | Core RP camera, component and contribution panel |
| Infinity Timings | Record Pass Timings. When recording is on, the previous frame's total and a Passes foldout with one row per pass sampler |
| Infinity Mesh | Entity, element, pass-cache and cached-command counts, Override Mesh Backend, the backend enum when override is on, requested backend, actual backend, and the backend reason |

The Infinity panels, Debug View and capture are compiled only when UNITY_EDITOR or UNITY_ENABLE_CHECKS is defined. A Release player has none of them. Choosing a view in one panel clears the other panels' views. A view whose producer did not run is magenta; the sideband views (rendering layers, subsurface profile, diffuse ratio, mixed light visibility) are magenta when no reader allocated the sideband for that camera. The debug view is not serialized on the pipeline asset. Probe and preview cameras do not take a debug view. Game, Scene and VR cameras can.

Light and reflection-probe complexity count the lights and probes the clustered loop visits for that pixel's tile and depth bin. They do not count lights that pass the pixel's lighting test. Red is the top of Complexity Range.

## Scene view Draw Modes

The Scene view menu has one section per Infinity panel: Infinity Material, Infinity Lighting, Infinity Screen Space and Infinity Rendering. There is no Volume section. A mode replaces the debugger view for that Scene view. Shaded restores the debugger view. While Infinity is active, built-in modes the pipeline does not render, including shadow cascades, overdraw and the deferred validation modes, are disabled.

## Render Graph Viewer

The viewer is a separate window. Its layout, colors and selection fields are in [Editor tools](editor.md).
