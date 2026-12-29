# Infinity asset upgrade

A one-time Editor script that moves a project's assets onto the Infinity Shader material library. Unity does not compile
this folder (`~`): copy `InfinityAssetUpgrade.cs` into an `Editor` folder of the project for the upgrade, and delete it
afterwards. The same file compiles against the old and the new package.

## What it changes

| Source | Result |
|---|---|
| Materials on `InfinityPipeline/InfinityLit` | `InfinityPipeline/Surface` (same GUID, main object `-6465566751694194690`). `_MainTex` → `_BaseMap` (the old shader sampled `_MainTex` unconditionally regardless of *Use Base Color Tex*); `_BaseColorTile` → `_BaseMap_ST` scale; `_NormalTexture` → `_NormalMap`; `_Reflectance` → `_Metallic`; *Iridescence* → `_IRIDESCENCE`, `_Iridescence` 1 and `_IridescenceThickness` from `_Iridescence_Distance`. `_PixelDepthOffset`, `_ZTest` and `_ZWrite`, which never took effect, are removed. |
| Materials on `InfinityPipeline/InfinitySkin` | The Skin preset of `InfinityPipeline/Surface`: `_SUBSURFACE_SCREENSPACE` and `_MULTILOBE`, `_MainTex` → `_BaseMap`, `_NormalTexture` → `_NormalMap`, `_OcclusionTexture` → `_OcclusionMap`; the profile index, lobe and occlusion values keep their names. |
| Materials on `InfinityPipeline/Unlit` | `_MainTex` → `_BaseMap` with its scale and offset; `_Cutoff` → `_AlphaCutoff`. |
| Materials on the four terrain shaders | The composed terrain shaders (same GUIDs); `_ZTest` and `_ZWrite` removed. |
| Materials on `InfinityPipeline/InfinityDecal` | `InfinityPipeline/Decal` (same GUID; a hand-written shader, so its main object is unchanged). `_MainTex` → `_BaseMap`, `_Specular` → `_SpecularLevel`; `_Occlusion`, which multiplied the base color, is folded into `_BaseColor`. The affect choices keep their defaults (all on), which is what the drawn passes did. |
| Clustered decals in the open scenes and in prefab assets | Their look moves from the component (`clustered*`) to a material: each distinct look becomes one `InfinityPipeline/Decal` material in `Assets/InfinityAssetUpgrade/` (named by the look, so a second Apply reuses it) that the decal's renderer gets. Capture refuses while a scene holding a clustered decal, or an instance of a prefab with any decal, is not open; a prefab instance that follows its prefab and has the prefab's look inherits the material without an override. The materials get the Decal target's pass enables and replace masks. |
| Raster reflection volumes in the open scenes and in prefab assets | **Blend Distance** becomes meters: the old share of the unit cube times the volume's smallest scale. **Cubemap** and **Intensity** move from the volume's material (`_ReflectionCube`, `_Intensity`) to the component. Capture refuses while a scene that holds a volume, an instance of a prefab with a volume, or is saved as binary is not open, and lists those scenes. A prefab instance that follows its prefab and would receive the prefab's own value is left to inherit it, so Apply adds no override; a volume Apply cannot find is reported. |
| Materials on `InfinityPipeline/RasterReflection` (formerly `InfinityRasterReflection`, same GUID) used by a captured volume | `_ReflectionCube`, `_Intensity` and `_ReflectionBlendDistance` removed. A material no captured volume uses keeps them. |
| Lights in the open scenes and in prefab assets | `InfinityAdditionalLightData` becomes the light's authority: Apply adds it to every bare Light (with **Maximum Distance** 0, since a bare light had no distance fade) and writes the captured native values into it: color, color temperature and its toggle, intensity, display unit, lux distance, range, spot angles, cast shadows, shadow strength, biases and near plane, cookie and cookie size, caster layers (the native rendering layer mask, four channels). A light whose old component had no authored shape gets the shape the old package derived from the native type and extent. Values come from the manifest, never from the live native Light. Prefab assets are applied first; an instance that follows its prefab and would receive the same value inherits it. Capture refuses while a scene that holds a Light, or an instance of a prefab with a Light, is not open. |
| Animation clips (`.anim`) with curves on a Light's mirrored fields | Retargeted to the same field of `InfinityAdditionalLightData` (`m_Color.*`, `m_Intensity`, `m_Range`, `m_SpotAngle`, `m_InnerSpotAngle`, `m_ColorTemperature`, `m_UseColorTemperature`, `m_LuxAtDistance`, `m_Shadows.m_Strength/m_Bias/m_NormalBias/m_NearPlane` → `m_Shadow*`, `m_CookieSize2D.*` → `m_CookieSize.*`). Curves on `m_Enabled` and `m_BounceIntensity` stay on the Light. Other Light curves and curves inside imported model clips are reported for a manual retarget. |
| Every serialized reference in `Assets/**/*.asset` and `*.mat` to a replaced shader | Repointed to the composed shader's main object. |
| References to deleted package assets (the offline look-up table baker, its textures, `M_DefaultLit`, `M_ShadowScatter`) | Reported, never rewritten. |

After the property moves, Apply runs the package's own `MaterialKeywordUtility.ApplyTextureKeywords` on every
non-terrain material and `MaterialRouteUtility.ApplyPassState` on Surface materials, so texture keywords follow the
assigned maps and the pass enables, route and stencil reference follow the material's features. Decal materials get
`DecalTargetUtility.ApplyPassState`: the pass enables of their target and the color masks of Replace Normal. Unlit,
terrain and decal materials take no surface route.

Apply reports what it cannot carry over instead of guessing: a normal map tiled differently from the base map (Surface
tiles every map by `_BaseMap_ST`), a material variant whose overrides need review, and a single-channel occlusion map
(Surface reads occlusion from G; the old skin shader read R).

## Steps

1. Close every other Editor on the project and commit or back up the working tree. Capture a baseline:
   `python3 Tools/AssetBaseline.py capture --project <project> --package <package> --run <project>/intermediate/infinity-asset-upgrade/baseline`.
2. On the **old** package, copy the script into `Assets/Editor/`, let it compile, open the scenes that contain lights, raster
   reflection volumes or clustered decals and run **Tools > Infinity Asset Upgrade > 1. Capture (old package)**. It writes `<project>/intermediate/infinity-asset-upgrade/<run>/manifest.json` and changes
   nothing.
3. Switch the project to the **new** package and wait for import. Materials show a missing shader until the next step.
4. With the same scenes open, run **Tools > Infinity Asset Upgrade > 2. Apply (new package)**. It saves only the assets
   and scenes it changed and writes `apply-report.json` beside the manifest, listing every change and warning per asset.
5. Run Apply again: the report must list no change (`changedAssets` 0). Apply writes the manifest's values, so run it before editing lights by hand: a later Apply (for example after opening a scene it reported as not loaded) overwrites edits made to lights the manifest holds.
6. Compare against the baseline (`python3 Tools/AssetBaseline.py compare --run <baseline run>`): the delta is exactly the
   assets in the report. The composed shaders' main object identifier change in material `m_Shader` references is the
   approved part of that delta.
7. Delete the script and the `intermediate/infinity-asset-upgrade` folder. Keep `Assets/InfinityAssetUpgrade/`: its
   materials are the clustered decals' looks.
