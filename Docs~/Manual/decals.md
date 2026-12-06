# Decals

Add **Decal Component** to a GameObject with a MeshRenderer and a decal material (InfinityPipeline/Decal or an Infinity
Shader Graph with the Decal material). The GameObject's box (unit cube scaled by the transform) is the projector: it
projects along its -Y axis onto every opaque surface inside the box, changing base color, normal, roughness, metallic
and specular level.

- **Size**: the transform scale; the box handle in the Scene view resizes it while keeping the opposite face in place.
- **Draw Order**: higher draws later (on top).
- **Execution Mode**: Drawn draws the renderer with the material's target; Clustered uploads the decal instead (below).
- **UV Scale / UV Bias**: applied to the projected UVs (object xz + 0.5).
- **Start / End Angle Fade**: surfaces turned away from the projector's up axis fade out between the two angles
  (180 / 180 disables the fade).
- **Light Channels**: a clustered decal affects only the surfaces inside its box that share one of its four light
  channels. DBuffer and GBuffer-target decals affect every opaque surface inside the box.

## The decal material

The look of an `InfinityPipeline/Decal` material is the same on every path:

- **Base Map** and **Base Color**: RGB color and A opacity.
- **Normal Map** and **Normal Scale**: a tangent normal in the projector frame, x along the box's right axis and y along
  its forward axis (the projected v). Without a map the decal normal is the projector's up axis.
- **Mask Map**: R scales metallic, G is occlusion (it darkens the base color), B is material opacity (it weights
  roughness, metallic and specular level), A scales roughness.
- **Roughness**, **Metallic**, **Specular Level**.
- **Affect Base Color**, **Affect Normal**, **Affect Material**: which surface attributes the decal changes.
- **Target** (drawn decals): DBuffer draws into the DBuffer before the GBuffer, so baked indirect light and forward
  materials follow the decal. GBuffer blends base color and metallic onto the GBuffer after it is written; roughness,
  specular and the octahedral normal are not blended. Set **Replace Normal** to clip-replace, where the decal covers at
  least half, the GBuffer attributes it affects: base color, the normal (Affect Normal) and roughness, metallic and
  specular (Affect Material, not weighted by the mask's B). Use the DBuffer target for soft roughness, specular and
  normal edges. GBuffer-target decals leave baked indirect light in the old color.

A Shader Graph decal has the same Target and Replace Normal; its graph supplies the rest.

## Clustered decals

A clustered decal is not drawn: the pipeline reads its renderer's material (it must be `InfinityPipeline/Decal`; any
other material is an error) and applies it inside every deferred and forward surface. Its maps are copied once into
texture arrays sized on the pipeline asset (**Decal > Clustered Decal Maps**: Map Resolution and Map Slots per array),
and copied again when a map changes or is reimported. An array takes its memory only once a clustered decal uses a map of
its kind. The arrays hold every map at one square resolution with trilinear filtering and
repeat wrapping, so a map's own filter and wrap settings do not apply, and a map without mip maps flickers when small.
When the distinct maps of one frame exceed Map Slots, or Map Resolution is 0, the decals whose maps found no slot draw
nothing and the Editor warns.

## What receives decals

Unity Terrain draws in the depth prepass, so DBuffer decals project onto terrain like any other opaque surface. The
additive pass of a terrain with more than four layers applies no decals.

Surface, LayeredSurface, Shader Graph Lit and terrain apply DBuffer and clustered decals in the GBuffer, and forward
surfaces apply them again before shading, so deferred and forward surfaces receive them the same way. Indirect diffuse
is computed from the decaled base color. Hair does not receive DBuffer or clustered decals. A direct GBuffer decal
changes the base color after that light was written and does not retint it: its baked indirect light keeps the color of
the surface beneath. Use a DBuffer or clustered decal where the indirect light must follow the decal color.

Verification state: see [FeatureStatus](../Project/Status/FeatureStatus.md).
