# Shader authoring

A surface shader in InfinityRP is a composition, not a hand-written ShaderLab file. An `.infinityshader` names the parts
it is made of; Unity imports it into an ordinary shader that materials use. The parts live in `.infinityshaderlib`
libraries and in HLSL components under `Shaders/Library`. The package's own shaders (`Shaders/Surface/`) and libraries
(`Shaders/Composition/`) are the reference examples.

## How a composition becomes a shader

`InfinityShaderImporter` compiles the composition in memory every time the file, an imported library or a dependency
shader changes, then calls `ShaderUtil.CreateShaderAsset`. The shader is the asset's main object; two sub-assets sit beside
it: the material schema the inspector draws from, and the generated ShaderLab as a text asset. **Assets > Infinity >
View Generated Shader** writes that text to `Temp/InfinityShaderComposition/` for reading. A composition error is reported
in the Console with file, line and column, and the asset imports as a magenta error shader.

The compiler:

1. parses the shader and every library it imports;
2. resolves the geometry, surface and shading components, the features and the passes;
3. lays out one `UnityPerMaterial` constant buffer, identical in every pass (the SRP Batcher contract), and declares every
   material texture and sampler;
4. specializes each pass: the stage inputs its components and features require, the keywords that reach its kind, its
   render state;
5. writes ShaderLab and the material schema.

## Libraries

An `.infinityshaderlib` holds declarations. Every statement ends with `;`; comments are `//`.

```
import "Packages/com.infinity.render-pipeline/Shaders/Composition/Passes.infinityshaderlib";

geometry Mesh { hlsl "Packages/.../Geometry/MeshGeometry.hlsl"; }

surface Standard
{
    hlsl "Packages/.../Material/StandardSurface.hlsl";
    requires position, normal, uv0;
    coverage requires uv0 when _ALPHATEST_ON;
    parameters { group "Base" { color _BaseColor "Base Color" main = (1, 1, 1, 1); } }
}

shading Surface
{
    hlsl "Packages/.../Shading/SurfaceShading.hlsl";
    requires position, normal;
    routes deferred, forward;
    subsurface _SUBSURFACE_SCREENSPACE;
}
```

**Components.** `geometry`, `surface` and `shading` name one HLSL file each and the inputs it needs.

- `requires` lists stage inputs: vertex `normal`, `tangent`, `uv0`–`uv3`, `color`, `previousposition`; fragment
  `position`, `normal`, `tangent`, `uv0`–`uv3`, `color`, `motion`, `frontface`. `when K1 || K2` makes the one input it
  follows conditional on a keyword (`requires normal when _WIND, color when _WIND;`). A geometry's `requires` are vertex
  inputs; a keyword no listed feature declares never holds. `coverage requires` is what alpha clipping alone needs.
- `parameters` declares the component's material properties in groups. `group "Layer {i}" repeat 4` repeats a group with
  `{i}` replaced by 0..3.
- A shading component declares the routes its shaders may take (`deferred`, `forward`) and the keyword that marks pixels
  for screen-space scattering.

**Parameters.** `float`, `int`, `toggle`, `color`, `vector`, `texture2D`, `texture2DArray`, `textureCube` and
`enum("A", "B")`, then the property name, the display name, attributes and `= default`. Attributes: `range(min, max)`,
`sampler(_OtherTexture)` (share a sampler), `tooltip("…")`, `hidden`, `hdr`, `gamma`, `scaleoffset`, `main`, `normal`,
`perrenderer`, `state` (a render-state value, outside `UnityPerMaterial`) and `engine` (set by Unity, not by the material).

**Features.** A feature is one material local keyword, or one of a set:

```
feature Coating
{
    display "Coating";
    keywords _COATING;
    forward;
    stage fragment;
    passes gbuffer, forward, translucent;
    parameters { group "Coating" { float _CoatMask "Coat Mask" range(0, 1) = 1; } }
}
```

| Statement | Meaning |
|---|---|
| `keywords K` or `keywords K1 K2` | The keyword, or a set the inspector offers as a popup (`options "A", "B"`) |
| `passes k1, k2` or `passes all` | Pass kinds the keyword reaches: `shadow`, `depth`, `gbuffer`, `forward`, `emissive`, `motion`, `translucent`, `meta`, `unlit`, `basemap` |
| `stage fragment` | The keyword compiles in the fragment stage only. A feature that adds a stage input may not use it |
| `forward` | The feature needs the forward route; the material takes it when the feature is on |
| `auto _Texture` | The keyword follows an assigned texture (`MaterialKeywordUtility.ApplyTextureKeywords`) |
| `displacement _Bound` | The feature moves vertices by at most the float property `_Bound` in meters: tag `InfinityVertexDisplacement`, read by `MaterialRouteUtility` (mesh entities enter the motion pass and grow their bounds; the material asks for motion vectors every frame). Not with `stage fragment` |
| `option` | Drawn among the surface options instead of the feature toggles |
| `owner engine` | Unity sets the keyword on the material (`multi_compile_local`); otherwise the material owns it (`shader_feature_local`) |
| `requires …`, `parameters` | Inputs and properties that exist only in shaders that list the feature |

**Passes.** A pass names its LightMode, its kind, its render state, its pipeline keywords and the files it includes:

```
pass GBuffer
{
    name "RasterGBufferPass";
    lightmode "RasterGBufferPass";
    kind gbuffer;
    state "ZTest Equal", "ZWrite Off", "Cull [_CullMode|Back]";
    stencil { Ref "[_StencilRefGBuffer|2]"; ReadMask 6; WriteMask 6; Comp Always; Pass Replace; }
    pragmas "multi_compile _ INFINITY_LOD_DITHER", "multi_compile _ INFINITY_SIDEBAND";
    stages surface, shading;
    requires fragment position, normal, uv1;
    include "Packages/.../Pass/PassCommon.hlsl";
    include shading;
    include material;
    include geometry;
    include surface;
    include "Packages/.../Pass/GBufferPass.hlsl";
}

passset Opaque { Shadow, ShadowCaster, Depth, GBuffer, Forward, Motion; }
```

- `state "[_Property|Fallback]"` reads a material property only when the shader declares it, else the fallback.
- `stages` says what the pass evaluates: `coverage` (alpha clip only), `surface` and `shading`; the inputs of those parts
  join the pass's own `requires vertex …` and `requires fragment …`.
- `include` adds a file, or a slot: `material` (the generated declarations), `geometry`, `surface` and `shading` (the
  shader's components). `define NAME` and `tag "Key" = "Value"` add a define and a pass tag; `vertex` and `fragment` name
  the entry points.
- Infinity LightModes and pass names use the `Raster` prefix; Unity's `ShadowCaster`, `MotionVectors`, `Meta` and
  `SRPDefaultUnlit` keep their names.

## Shaders

```
import "Packages/com.infinity.render-pipeline/Shaders/Composition/Surface.infinityshaderlib";

shader "InfinityPipeline/Surface"
{
    category surface;
    geometry Mesh;
    surface Standard;
    shading Surface;
    feature NormalMap, MaskMap, Coating, Sheen;
    passes Opaque, Emissive, Translucent, Meta;
    meshinstancing;
    instancing "procedural:SetupInfinityInstance renderinglayer";
    tag "RenderType" = "Opaque";
    inspector "InfinityTech.Rendering.Editor.InfinityMaterialGUI";
    preset "Coated" { feature Coating; _SurfaceRoute = 1; _CoatRoughness = 0.05; }
}
```

- `passes` lists pass sets or single passes. `meshinstancing` lets `MeshComponent` draw the shader (it adds the
  `InfinityMeshInstancing` tag); `instancing "…"` writes the instancing options.
- `dependency "BaseMapShader" = "<.infinityshader path>"` names a shader Unity's terrain needs; it resolves to the composed
  shader's name.
- `parameters` adds properties of the shader itself; `preset "Name" { feature F [K]; _Property = value; }` defines an
  inspector preset. Presets are not stored on materials: the material's keywords decide which one the inspector shows.

The compiler writes the routing tags (`InfinityRoutes`, `InfinityForwardKeywords`, `InfinitySubsurfaceKeyword`,
`InfinityTextureKeywords`, `InfinityVertexDisplacement`) from the shading component and the features;
`MaterialRouteUtility` reads them.

## HLSL components

A component file defines the functions its slot promises and declares no material parameter: the compiler declares every
property and texture before the components. The exception is data Unity binds itself (the terrain heightmap and layer
textures), which the component that reads it declares.

| Slot | Defines |
|---|---|
| geometry | `Attributes`, `Varyings`, `GeometryVertex`, `GeometryFragment` → `SurfaceGeometry`, from the `INFINITY_ATTRIBUTE_*` and `INFINITY_VARYING_*` defines the compiler emits |
| surface | `SurfaceData EvaluateSurface(SurfaceGeometry)`, `float SurfaceCoverage(SurfaceGeometry)`, `SURFACE_ALPHA_CUTOFF` |
| shading | The model: `ShadingData`, `PrepareShading`, `EvaluateDirectLight`, `GeometryDiffuseColor`, `EvaluateEnvironmentDiffuse`, `EvaluateEnvironmentSpecular`, `ExportSurfaceProxy`, `SubsurfaceProfile` |

`SurfaceData` (`Shaders/Library/Material/SurfaceData.hlsl`) is the contract between surface and shading. Its optional
fields exist only when their feature keyword is on, so a surface writes `surface.coatMask` inside `#if defined(_COATING)`.
Sample material textures with `InfinitySampleSurface2D`, which applies the temporal mip bias.

## Snapshots

Every composition of the package has a reviewed copy of its generated ShaderLab in
`Tests/Editor/ShaderComposition/Snapshots~/`. **Window > Infinity > Developer Tools > Shaders > Write Composition Snapshots** (or
`dotnet run --project Tools/ShaderComposition~/Harness -- snapshot`) rewrites them; `Tools/StaticCheck/static_check.py`
fails when a snapshot does not match its inputs or the compiler. A compiler change raises
`ShaderCompositionCompiler.Version`, which reimports every composition.
