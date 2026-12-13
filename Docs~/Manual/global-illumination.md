# Global Illumination

Global Illumination is the pipeline's own world-space light field: the surfaces of a baked volume are relit every frame from the current Infinity lights, the sky and their own bounces, and every surface without a lightmap samples the result in place of Adaptive Probe Volumes. Lights may change color, intensity and enable state and the sky may change without a bake; moving a light, changing static geometry or editing a material needs either a refresh producer (below) or a new bake.

## Setup

1. On the RP Asset, set **Light Probe System** to **Global Illumination** and pick the **Profile** under it. The profile fixes the probe spacing, the gather directions and the resident capacities; scene assets are baked per profile.
   | Profile | Finest probe spacing | Gather directions | Shading pages around the camera |
   |---|---|---|---|
   | Mobile | 1 m | 32 | 4 |
   | Standard | 1 m | 64 | 9 |
   | High | 0.5 m | 64 | 27 |
2. Add **InfinityRenderer → Global Illumination Volume** to an empty GameObject and set its **Size** to cover the playable space (pages are 32 m cubes).
3. Press **Bake** on the volume, or **Window → Infinity → Lighting → Bake Global Illumination** for every volume. The bake runs in the background (cancel from the progress bar); it writes `<Scene>_GlobalIllumination/<Volume>_<Profile>.bytes` and `.asset` next to the scene and assigns them to the volume. Save the scene to keep the assignment.

The bake reads static casters within the volume grown by twice its transport distance: static Mesh Components with **Affect Indirect Lighting**, and MeshRenderers that are static shadow casters. Albedo is the material's diffuse reflectance, **Base Color** times one minus **Metallic** with its maps averaged over each surfel, and emission its **Emission** with its map; Surface and LayeredSurface materials are evaluated by the shader itself, other shaders bake their color properties only. A gather ray that leaves the volume's transport distance counts as sky only when nothing stands farther along it, so a hall larger than the transport distance does not see the sky through its walls. Every enabled Infinity light is a cooked light.

## Runtime behavior

- **Residency.** Pages near the camera shade; their neighbors relight. A page starts shading after it and the pages it reads have been relit and all its probes gathered once, so new pages fade in over the first frames.
- **Budgets.** RP Asset → Global Illumination: **Relight Surfels Per Frame** and **Gather Bricks Per Frame** bound the solver's work per frame; a larger scene converges over more frames, never by doing more work in one.
- **Visibility backend** (RP Asset → Global Illumination → Visibility Backend). **Automatic** uses shadow rays when the asset enables ray tracing on hardware, otherwise **Shadow Map**. **Ray** without hardware ray tracing is a configuration error: it is logged once and Global Illumination stays off until the setting or the device changes. **Visibility Surfels Per Frame** bounds the surfels whose light visibility is refreshed each frame, whichever backend refreshes them; with a budget of 0 the field is pure cook. The Shadow Map backend renders one light's shadow views per frame (the next light with stale visibility) and reads them at the surfels; Ray traces any light. Both see the same occluders: geometry with **Affect Indirect Lighting** that casts shadows, and MeshRenderers that cast shadows, moving ones included; a moving occluder refreshes the visibility of the lights it can shadow.
- **Runtime transport** (hardware ray tracing only). **Transport Probes Per Frame** above 0 traces a baked volume's probes again near geometry that moved or changed (moving Mesh Components with **Affect Indirect Lighting** take part in the bounce), within that many probes per frame. **Synthesize Pages** fills the pages around the camera that no volume covers with probes traced at run time (2 m apart at Standard, 1 m at High), so a scene works without a bake; it needs a transport budget. Without hardware ray tracing either option is a configuration error that turns Global Illumination off. Dynamic surfaces bounce their direct light and the sky, using their material's color constants.
- **Reflections.** The bake places reflection captures where they see the most nearby surface (up to 32 per volume); each covers the room around it. Near the camera they are relit from the field's surfels within **Reflection Faces Per Frame** and blend into the reflection probe atlas below every authored Reflection Probe, so moving lights and sky changes reach diffuse reflections without rebaking. **Max Reflection Probes** on the RP Asset bounds how many cubes a camera keeps, authored and relit together.
- **Debug views** (Rendering Debugger → Lighting): **Global Illumination Irradiance** shows the field's irradiance at each surface, **Global Illumination Cells** the cell that answered (green Fast, orange Boundary, red Boundary with no probe in sight, grey none), **Global Illumination Residency** the page level (green shading, blue relight only, grey none). They show Missing until the field is published. **Window → Infinity → Create Global Illumination Fixtures** builds five validation scenes (furnace room, thin wall, moving light, sky only, dynamic occluder), each with notes on what to check.
- **Falling back.** A position outside the shading pages continues with the Light Probe Proxy Volume, the light probes and the sky, as in [Baked lighting](baked-gi.md).
- **Bare lights.** Only lights with Infinity Light Data are relit or cooked ([Lights](lights.md)).
- **Memory.** The field's GPU memory follows the baked volumes: each profile capacity is lowered to what the largest pages the residency can hold need, up to the profile's limit.
- **Payload format.** A volume asset baked before the current payload format (3) is counted as rejected and contributes nothing; bake it again.

## Limits

A material edit is captured again at run time (**Capture Surfels Per Frame**); a script that changes a material property at run time calls `MaterialChanges.Notify(material)`. Without runtime transport, moved static geometry keeps its cooked gather sources; relit reflection captures show the field's diffuse surfaces (a mirror-like surface reflects as its surfel's diffuse light); there are no second-order probes, and volumetric fog and clouds keep the sky ambient. Ambient occlusion radius is a Volume setting; a larger GTAO radius suits the field's soft contact.

Runtime results, images and the Unity Test Runner are unverified on this build; see [Feature status](../Project/Status/FeatureStatus.md).
