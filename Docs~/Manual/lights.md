# Lights

## Ownership

| Data | Owner |
|---|---|
| Analytic source shape, color, intensity, emission display unit, color temperature, range, spot angles, lux reference distance, Cast Shadows (on/off), strength, bias, near plane, caster layers, cookie and cookie size, intensity edit mode, shadow filter, shadow distance, update mode, light-layer mask, diffuse and specular weights, contact shadows, volumetrics, maximum distance, IES profile | `InfinityAdditionalLightData` |
| Bake mode, indirect multiplier (bounce intensity), culling mask | Unity `Light` |

`InfinityAdditionalLightData` is the light. InfinityRP renders only lights that have it: a bare `Light` is not rendered in raster, ray tracing or global illumination, and the Light inspector shows a warning with **Add Infinity Light Data**, which adopts the Light's current values so nothing changes on screen (the Render Pipeline Wizard has the same fix for every open scene). The native `Light` mirrors the component's values so Unity's culling, the lightmapper and gizmos match the renderer; the component writes that mirror on every edit, never on load. Scripts edit the component's properties (`intensity`, `color`, `range`, `castShadows`, `SetShape`, ...): writing a mirrored field of the native `Light` directly is not seen by the renderer. Projects from earlier versions move with `Tools/AssetUpgrade~`, which adds the component to bare lights and moves animation curves on those fields to it.

`LightSourceShape` is the analytic emitter and distribution: `kind` (`Directional` or `Local`), `emitter` (`Round`, `Rectangle`, `Disk`), `distribution` (`Omnidirectional`, `Hemisphere`, `Cone`, `Pyramid`, `ParallelBox`), source radius, source length, source width and height, barn-door angle and length, sun angle, pyramid aspect and box size. The component's shape is the authority; it writes the derived native fields (`type`, `shapeRadius`, and in the Editor `areaSize` and `shadowAngle`).

The light's radiance is its linear color × color-temperature tint × canonical intensity. The canonical intensity is stored in **Lux** (`Directional`, `ParallelBox`), **Candela** (`Point`, `Sphere`, `Line`, `Tube`, `Cone`, `Pyramid`) or **Nits** (`Rectangle`, `Disk`, `Disk + Cone`). Switching the display unit converts the shown value without altering emission. **Intensity Edit Mode** (`PhysicallyBased`, `PreserveFlux`, `Artistic`) controls how canonical intensity responds when editing emitter dimensions or spot angles. A camera that sees no directional light has no sun: the sky and the sky ambient are black until one exists. The sky ambient is energy-exact: under a uniform sky of radiance L a white surface reflects L (white-furnace test), so it is about 2.6× dimmer than in versions before this calibration; scenes tuned against the old ambient need their Sky Light diffuse intensity or exposure revisited.

`Cast Shadows` enables shadows; `Shadow Filter` selects the filtering method (`Hard`, `PCF`, `PCSS`, `VSM`, `EVSM`); Unity's legacy Hard/Soft choice has no effect. A disabled additional-data component is not rendered, but its shape can still reach the lightmapper.

The GPU light record has no shape enum. Shape is the combination of these parameters and record flags.

When applying or reverting a Prefab instance's light overrides, include both Light and Additional Light Data, so the native mirror stays equal to the component.

## Shapes

| Kind / Emitter | Distribution | Parameters | Native carrier |
|---|---|---|---|
| Directional / Round | Omnidirectional | Sun Diameter (default 0.5357°) | Directional |
| Local / Round | Omnidirectional | Source Radius (`0` = Point, `>0` = Sphere), Source Length (`>0` = Line or Tube along local X) | Point, or Tube when length `> 0` |
| Local / Round | Cone, Pyramid, ParallelBox | Spot angles + Source Radius (`Cone`/`Pyramid`), Aspect Ratio (`Pyramid`), Beam Width/Height (`ParallelBox`) | Spot, Pyramid or Box |
| Local / Rectangle | Hemisphere | Source Width, Source Height, Barn Door Angle and Length along forward | Rectangle |
| Local / Disk | Hemisphere | Source Radius, one-sided emission | Rectangle for realtime culling; Disc to lightmapper |
| Local / Disk | Cone | Source Radius + Outer/Inner Spot Angles (shifted-apex rim cone, Realtime only) | Rectangle for realtime culling |

A tube's diameter is twice its source radius. Line, Tube and Disk + Cone lights are realtime only; the lightmapper skips them (and prompts to switch Mixed/Baked lights to Realtime when edited in the Inspector).

Specular evaluation uses continuous Karis representative-point construction and quadrature-widened energy normalization so large sources converge to the punctual result at distance. Diffuse uses horizon-clipped Sutherland-Hodgman polygon integration for rectangles, exact horizon-clipped tilted-ellipse integration for disks and Frostbite V3 Lambertian capsule integration for tubes and lines. Volumetric fog and clouds share `EvaluateVolumeLocalLight`. There is no LTC table. Barn-door length narrows rectangle emission. Every shape can cast a realtime shadow. See [Shadows](shadows.md).

## Cookies and IES

The cookie is the Infinity component's cookie. Directional lights tile it over Cookie Size. Spot, pyramid and box lights project a 2D cookie. Point, sphere, line and tube lights use a cube cookie. Rectangle and disk lights use the cookie as an emission texture (including diffuse mip tinting in volumetrics). The IES profile on the Infinity component is the texture produced by the Core RP IES importer (`InfinityIESImporter`): a cube for any local light, and a 2D texture for cone, pyramid and disk-cone spots. Importing an `.ies` file while Infinity is active preserves IES photometric scaling and creates a light prefab. Cookies and profiles share one atlas. Resolution and maximum cookie size are on the pipeline asset.

## Layers and distance

There are four light channels (`ERenderingLayer`: Light Layer Default and Light Layers 1–3, Everything = all four). Light Layers on the Infinity component must intersect a receiver's channels; Caster Layers on the Infinity component select casters. A mask with a higher bit is an error, not a truncation: run **Window → Infinity → Lighting & Baking → Clamp Light Channels In Open Scenes** to keep the four channels of every renderer, light, Infinity light, mesh, decal and analytic occluder mask in the open scenes. The command records Undo, does not save, and warns about each mask left with no channel.

A deferred surface stores its channels in the sideband when the pipeline asset enables Rendering Layers; otherwise deferred surfaces receive every light. Forward surfaces always test their renderer's channels.

Mixed lights: see [Baked lighting](baked-gi.md#mixed-lighting). The Light inspector notes that a Mixed local light reads no shadowmask and warns when more than two Mixed directional lights use Shadowmask.

Local lights fade across Distance Fade meters before Maximum Distance and are skipped beyond it. Zero disables the limit. Infinity Rendering Debugger > Lighting reports how many lights were skipped.

## Baking

While Infinity is the active pipeline, its lightmapper delegate sends the analytic shape to Unity's lightmapper: sphere radius as the baked soft-shadow radius, sun angle as the penumbra, pyramid and box spots, inverse-square falloff and the inner spot angle. Intensities are not multiplied by π. The surface BRDF is normalized.

## Disk carrier

An authored disk uses a native Rectangle carrier because a native Disc is omitted from realtime culling and can revert to Baked during Undo deserialization. Disk identity and radius stay on the additional-data component. The lightmapper still receives a disk. Every component edit establishes the carrier; loading does not.
