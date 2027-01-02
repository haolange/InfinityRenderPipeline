# Shadows

在 Pipeline Asset 的 Lighting > Directional Shadows 调整级联。拖动彩条分界或输入数值，单位可在米与百分比间切换。两者编辑同一组累计边界。查看单位和折叠设置不会改写资产。减少级联数量时隐藏的分割值保留。

## Pipeline Asset

| Setting | Meaning |
|---|---|
| Cascade Shadow Map Resolution | Atlas of the shadowed directional light (2 × 2 cascades). |
| Cascade Count (1–4), Cascade Split Ratios, Cascade Blend Width | Splits as fractions of Shadow Distance; the last split ends at Shadow Distance. Pixels within Blend Width of a cascade's end blend into the next one. |
| Shadow Distance | Directional shadows end here and fade over its last 10% by the receiver's view depth; 0 turns realtime shadows off. A local light uses it unless its own **Shadow Distance** (Light → Shadows, `InfinityAdditionalLightData.shadowDistance`) is set: the light's shadow fades over the last 10% of that distance, by the receiver's view depth and by the light's nearest point (distance minus range), and is gone beyond it. A local distance may exceed this one; culling then reaches the longest local distance in use, which also widens the directional light's caster bounds. |
| Local Shadow Atlas Width, Local Shadow Atlas Height | Shared power-of-two quadtree atlas of local lights. Height `Same As Width` keeps it square. Tile tiers follow the shorter side (`minTile`–`maxTile`, e.g., `128`–`1024` at `2048`), so `8192 × 4096` holds twice the tiles of `4096 × 4096` at the same tiers for half the memory of `8192 × 8192`. |
| Max Shadowed Local Lights | Light-count budget. Every candidate first gets the smallest tile in priority order, so a light is dropped only when the count or the atlas cannot hold another smallest tile; the area left then upgrades lights in priority order toward their screen-size tiers. |
| Cached Shadow Atlas Width | Variable-resolution persistent atlas (`ShadowAtlasLayout`) for OnEnable / OnDemand lights. |
| Shadow Filter Quality | Low / Medium / High / Ultra presets or Custom (PCF radius, PCSS blocker / filter samples and maximum penumbra, EVSM exponent, light-bleeding reduction, moment blur). |

## Per light

**Cast Shadows** (Infinity Light inspector → Shadows) enables or disables shadows on the light (`LightShadows.Soft` when enabled, `LightShadows.None` when disabled).

**Shadow Filter** (Infinity Light inspector → Shadows) is the sole authority for shadow filtering:

- **Hard**: one depth comparison.
- **PCF**: tent filter built from GatherRed and manual comparisons (no comparison sampler).
- **PCSS**: shape-aware blocker search and penumbra estimate: oriented anisotropic box for Rect, projected segment + transverse disk for Line/Tube, isotropic disk for Sphere/Cone/Pyramid/Disk, with emitter-plane depth baseline (`apexOffset` subtracted) on Rect/Disk/DiskCone so near-emitter occluders produce full penumbra width, and integer tile clamping to avoid cross-tile bleed. Requires a non-zero physical emitter size (`Sun Diameter > 0` for Directional, `Source Radius > 0` or `Source Length > 0` for Round/Cone/Pyramid/Disk, `Source Width/Height > 0` for Rect); zero-size emitters (such as Point with zero radius/length or Parallel Box) fall back to PCF and display an info note in the Inspector.
- **VSM / EVSM**: a moment atlas at half resolution matching variable tile rectangles, built only for slices that use it, blurred separably, with light-bleeding reduction.

Volumetric fog and volumetric clouds always evaluate shadows in O(1) per sample via `SampleCascadeShadowVolumetric` / `SampleLocalShadowVolumetric`: lights using `VSM` or `EVSM` read the 1-tap moment atlas, while `Hard` / `PCF` / `PCSS` lights use a single tile-clamped `GatherRed` 2×2 bilinear depth lookup so high-step raymarching never executes multi-tap surface PCF / PCSS loops.

Every shape casts shadows: point, sphere, line and tube lights render six cube faces (capped at a quarter of the atlas's shorter side per face); cone, pyramid, disk-cone and box spots, rect and disk lights one tile (`SpotBox` orthographic, rect / disk from behind the emitter with a 120° field of view, `DiskCone` from its rim apex). A spot's screen-size tier follows its projection: past a 90° cone the wanted tile grows with the tangent of the half angle, so a wide cone asks for the texels its wider projection spreads out. Screen-space resolution tiers are kept per camera and use 1.25× / 0.75× hysteresis and a 0.25 s cooldown (real time, also in Edit mode) to avoid camera-jitter thrashing. A light that held a tile in that camera's previous frame ranks 1.25× higher, and after its tile changes it waits 0.25 s before taking a larger one.

**Shadow Update Mode** (local lights): Every Frame; On Enable (re-renders when enabled or when shadow/pose parameters or tile resolution tier change); On Demand (re-renders on first use and after `InfinityAdditionalLightData.RequestShadowMapRendering()`, or when downgraded by contention). Resolution changes relocate cached tiles cleanly without sampling stale texels. Cached tiles hold every caster as it stood at their last render.

## Shadowmask

The first two visible Mixed directional lights in Shadowmask mode (Lighting Settings Mixed Lighting = Shadowmask,
Quality Shadowmask Mode = Shadowmask) leave renderers marked **Static Shadow Caster** out of their realtime shadows and
take that occlusion from the shadowmask. Further Mixed directional lights and Mixed local lights read no shadowmask, so
they render every caster in realtime. Volumetric fog and clouds read no shadowmask either: use Distance Shadowmask when
static objects must shadow them.
Distance Shadowmask renders every caster in realtime up to Shadow Distance and uses the shadowmask beyond it.

## Contact shadows

Enable **Contact Shadows** on the light and the **Contact Shadow** Volume component. The sun traces one long ray per
pixel; up to 24 local lights (largest on screen first) trace short rays through the clustered list. Deferred and
Forward surfaces use them; volumetrics do not. Quality presets set the step counts.

## Debugging

Infinity Rendering Debugger → Shadows: Cascade / Local / Cached Shadow Atlas, Shadow Moments, Contact Shadows views, local atlas occupancy, tile resolution tier counts, downgraded (packed below the desired tier, including a cooldown-held upgrade) and dropped (no tile) light counts, and cached shadow render/eviction/relocation counters. Fixtures: Window → Infinity → Create Shadows Fixture and Window → Infinity → Create Shape Shadows Fixture.
