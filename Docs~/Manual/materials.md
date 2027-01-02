# Materials

InfinityRP's material library is a set of composed shaders. Each one is an `.infinityshader` file that Unity imports into
an ordinary shader (see [Shader authoring](shader-authoring.md)); a material uses it like any other shader.

| Shader | Use |
|---|---|
| `InfinityPipeline/Surface` | Opaque and translucent surfaces: metals, dielectrics, skin, cloth, coated and brushed materials, glass |
| `InfinityPipeline/LayeredSurface` | Two to four surface layers blended by vertex color or a mask |
| `InfinityPipeline/Hair` | Strand hair and fur cards |
| `InfinityPipeline/Unlit` | Emission only, opaque or translucent stage T2 |
| `InfinityPipeline/TerrainLit` | Unity Terrain |

## The inspector

The inspector draws the shader's own groups. **Preset** comes first: choosing a preset turns on its features and writes
its values. The preset is not stored: the popup shows the preset whose features the material's keywords match, or
*Custom*.

- **Surface Options**: Surface Route (Deferred or Forward), Translucent Stage (Opaque, T0, T1, T2), Cull and Alpha Clip.
- **Translucency**: Transmittance and the Refraction Strength of stage T1.
- **Base**: base color and map, metallic, roughness, specular level (0.5 is a reflectance of 4 %), normal, mask
  (R metallic, G occlusion, A roughness), occlusion and emission maps. All maps share the base map's tiling and offset.
- **Features**: one toggle per optical feature, each with its own group of values.

A map you assign turns its keyword on (`_NORMALMAP`, `_MASKMAP`, `_OCCLUSIONMAP`, `_EMISSIONMAP`); clearing it turns the
keyword off. A script that assigns maps calls `MaterialKeywordUtility.ApplyTextureKeywords(material)`.

| Feature | Keyword | Effect |
|---|---|---|
| Anisotropy | `_ANISOTROPY` | Stretches the highlight along the mesh tangent (positive) or across it (negative) |
| Coating | `_COATING` | A clear dielectric coat with its own roughness over the base |
| Sheen | `_SHEEN` | A velvet sheen lobe for cloth |
| Subsurface | `_SUBSURFACE_SCREENSPACE` or `_SUBSURFACE_PREINTEGRATED` | Skin: screen-space scattering of the diffuse light, or the pre-integrated response of compact lights at the surface curvature |
| Transmission | `_TRANSMISSION` | Thin sheets (leaves, paper) lit from behind |
| Second Specular Lobe | `_MULTILOBE` | A second highlight at a scaled roughness, mixed with the first |
| Iridescence | `_IRIDESCENCE` | A thin-film interference color |
| Wind | `_WIND` | The scene's wind zones bend the mesh about its pivot and sway branches and leaves ([Wind](wind.md)); any route |

Presets: Standard, Skin, Skin Pre-integrated, Cloth, Silk, Brushed Metal, Coated, Foliage (alpha clip, wind and
transmission, two-sided) and Glass.

## Routes and stages

**Surface Route** is Deferred or Forward. Both routes draw the GBuffer. The route also writes the stencil bit that lets
deferred shading touch the pixel. Anisotropy, Coating, Sheen, Subsurface, Transmission, Second Specular Lobe and
Iridescence shade in the forward pass: enabling one switches the material to Forward.

**Half Resolution** 适用于 T0、T2 和使用 T2 的 Unlit。默认 Full。烟雾可放 T0，让 T1 玻璃折射它。靠近镜头的特效可放 T2。每阶段先合成 Full，再合成 Half。需要互相穿插、精确运动或保持 UI 边缘时使用 Full。两种分辨率、原生 RendererList 和 Mesh 各自排序。相机禁用 Half 后，同组改以全分辨率绘制一次，材质选择保持不变。

外部材质不能只靠队列接入 Half。专属 `RasterTranslucentT0Pass`、`RasterTranslucentT2Pass` 用队列 5000 表达选择，颜色混合必须累积覆盖率，加法保持目标 Alpha。脚本改变队列后同步通知路由。

**Translucent Stage** Opaque draws the material opaque. T0, T1 and T2 draw it lit and premultiplied in that translucent
stage: T1 refracts the scene behind it. Base color alpha is coverage, how much of the pixel the surface covers.
**Transmittance** (in the Translucency group) is how much of the covered diffuse is replaced by the scene seen through the
surface; the Glass preset has coverage 1 and transmittance 1 in stage T1. Screen-space subsurface scattering needs an opaque stage.

`ValidateMaterial` only checks the material; pass enables change when you edit the material or assign the shader. A script
that changes `_SurfaceRoute`, `_TranslucentStage`, `_EmissionColor` or a feature keyword at runtime calls
`MaterialRouteUtility.ApplyPassState`.

Pipeline stencil uses three bits:

| Bit | Meaning |
|---|---|
| 0 | Object motion |
| 1 | Deferred shading |
| 2 | Screen-space subsurface scattering |

Bits 3–7 are free for a custom pass. The pipeline does not read or write them. There is no custom depth target. A pass that
only needs to mark pixels uses those five stencil bits.

Deferred opaque surfaces draw `RasterEmissivePass` when any channel of `_EmissionColor` is above zero. Shader Graph Lit has
no `_EmissionColor`. A deferred opaque graph keeps the pass on, and a black emission output adds nothing. The pass tests
stencil bit 1, so a stale pass enable cannot add emission to a forward pixel.

## Skin

Choose the **Skin** preset of `InfinityPipeline/Surface`. Set **Diffusion Profile Index** (0..14) to a slot of the pipeline
asset's Diffusion Profile list; the inspector warns when the slot is outside the list or empty, and such a skin is shaded
but not scattered. Skin uses roughness 0.45, specular level 0.35 (reflectance 0.028) and a second lobe.

- **Skin** scatters the diffuse light in screen space after forward shading, within the same profile. It is Forward
  opaque.
- **Skin Pre-integrated** needs no screen-space pass: point, spot and directional lights read the profile's pre-integrated
  table at the surface curvature (Curvature Scale multiplies the curvature the shader derives from the mesh).

## Layered surfaces

`InfinityPipeline/LayeredSurface` blends two to four opaque layers (**Layer Count**), each with base color, metallic,
roughness and its own tiling, and with **Layer Normal Maps** and **Layer Mask Maps** (R metallic, G occlusion, B height,
A roughness) a normal and a mask map per layer. Assigning a **Blend Mask** texture paints layers 2, 3 and 4 over layer 1
with its R, G and B; without one, the vertex color paints them. **Height Blend** sharpens each transition by the layers'
mask heights and Height Offset. **Coating** adds one coat over the result. Alpha Clip reads the first layer's base map alpha.

## Hair

`InfinityPipeline/Hair` shades strands with a fiber model in the forward pass. The base map alpha is coverage; use Alpha
Clip for cards. **Flow Map** bends the strand direction, which otherwise follows the mesh tangent. Hair has no
deep-opacity self-shadowing.

## Terrain

Use `InfinityPipeline/TerrainLit` on a Unity Terrain. Terrain draws a depth prepass, then its GBuffer pass on that depth;
decals and screen-space effects see the terrain like any other opaque surface. A TerrainLayer mask map is R metallic,
G occlusion, B height, A smoothness; a layer without one uses its Metallic and Smoothness sliders. The terrain material
inspector exposes Height Blend and per-pixel normals; `_MASKMAP` and `_NORMALMAP` are synchronized by
`InfinityTerrainLitGUI` during layer editing (Unity does not set them on `InfinityPipeline/TerrainLit` on its own).
Terrains with more than four layers add the extra layers' base color in an additive pass.

## Unlit

`InfinityPipeline/Unlit` writes base color times base map times vertex color. Translucent Stage T2 draws it in the last
translucent stage. Untagged and `SRPDefaultUnlit` passes are also accepted in the T2 renderer list.

## Converting materials

`Window > Infinity > Setup & Conversion > Material Conversion Wizard` lists the project's (or the selection's) Built-in Standard / Legacy /
Unlit, URP Lit / Complex Lit / Simple Lit / Unlit and HDRP Lit / Unlit materials and converts the checked ones in place
(Undo-able; references stay valid). `Edit > Rendering > Materials > Convert ... to Current SRP` uses the same converters.

- Base color and map with its tiling and offset, normal map and scale, metallic, smoothness (→ Roughness =
  1 − smoothness), occlusion map, emission color and map (when emission is on) and alpha clipping carry over.
- Specular-workflow sources become dielectric with Specular Level from the specular color.
- Transparent sources become translucent stage T0.
- Metallic-gloss and HDRP mask maps (their channels differ from the Surface mask), detail, height and parallax maps are
  listed as dropped.

Projects that used the previous InfinityLit, InfinitySkin, InfinityUnlit, InfinityDecal or terrain shaders, raster
reflection volumes or clustered decals upgrade with the one-time script in `Tools/AssetUpgrade~` (its README lists every
property it moves).
