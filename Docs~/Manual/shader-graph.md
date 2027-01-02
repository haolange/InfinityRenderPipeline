# Shader Graph

Create a graph from Assets > Create > Shader Graph > Infinity (Lit, Unlit, Decal), or add the Infinity target to an existing graph. The target is compiled into the Shader Graph editor assembly. Runtime code does not reference Shader Graph internals.

## Lit

Blocks are Base Color, Normal (tangent space), Metallic, Roughness, Specular Level, Emission, and Alpha and Alpha Clip Threshold when those features are used. Specular Level 0.5 is 4% reflectance. Target settings:

- Surface Route: Deferred (default, GBuffer) or Forward. Screen-space reflection and indirect diffuse do not trace forward pixels.
- Translucent Stage: None, T0 (lit, before the refraction pyramid), T1 (refraction) or T2 (after refraction).
- Blending Mode on translucent stages, Render Face, Alpha Clipping, Custom Editor GUI. Lit translucent stages write color premultiplied by Alpha, so Alpha and Premultiply both blend `One OneMinusSrcAlpha` and Additive adds the premultiplied color; Unlit writes straight color and alpha.

Lit graphs have the passes of `InfinityPipeline/Surface`: depth, GBuffer, emission, forward, motion, shadows, the translucent stages, and Meta for baking. Each graph pass hands its blocks to the same shading functions and the same Surface shading model as the composed shaders, so a graph and a Surface material with equal inputs shade alike, translucent stages included (lit and premultiplied). A deferred opaque graph keeps `RasterEmissivePass` enabled, because emission is the graph output rather than `_EmissionColor`; a black output adds nothing. Lightmaps, shadowmask, light probes, light-probe proxy volumes, Adaptive Probe Volumes and decals apply. Lit graphs carry `InfinityMeshInstancing`, so `MeshComponent` draws them with GPU Instancing on the material. The graph material GUI edits routing. The Occlusion block scales the graph's indirect diffuse; it never darkens emission or direct light. Lit graphs have none of Surface's optical features and do not scatter: use the Skin preset of `InfinityPipeline/Surface`.

## Unlit and Decal

Unlit draws in translucent stage T2. Decal graphs project through the box: Base Color, Normal, Metallic, Roughness, Occlusion and Alpha. The material's Target (the decal inspector) selects the DBuffer pass or the GBuffer blend; Replace Normal clip-replaces the GBuffer sample. Assign the material to a Decal Component in Drawn mode: a clustered decal takes its look from an `InfinityPipeline/Decal` material only.

## VFX Graph

在粒子 Output 的 Inspector 里选择 Lighting、Stage 和 Half Resolution。Lit 复用管线表面光照，Unlit 直接输出粒子颜色。T0 参与雾和折射背景，T2 在折射之后合成。软粒子读取不透明深度。细线与高频纹理宜用 Full。

原生 Full 透明粒子的 Sorting Priority 从 −50 到 50，对应队列 3000 到 3100。Half 固定在 5000。

使用 Shader Graph Output 时选 Infinity Lit 或 Unlit 图，渲染阶段和混合由图决定。Decal 不作为粒子 Output。验证时看 Frame Debugger 的 “VFX.ParticleSystem.RenderQuadIndirect”，只出现 `VFX.Update` 不代表有实际绘制。

## Limits

Scene Depth is available in decal graphs only. Scene Color is available in T1 only. The Fog node returns no fog. Motion vectors assume rigid object motion. Vertex animation in the graph does not reach the previous position.
