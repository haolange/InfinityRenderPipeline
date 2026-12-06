# Wind

Unity WindZones blow on `InfinityPipeline/Surface` materials with the **Wind** feature (the Foliage preset turns it on).
Create one from *GameObject > Rendering > Infinity > Wind Zone (Directional)* or *(Spherical)*, or add a WindZone to any
GameObject: the Editor adds **Infinity Additional Wind Zone Data**, which registers the zone with the pipeline (the
Render Pipeline Wizard adds it to zones that lack it).

## Wind zones

The WindZone sets the wind:

- **Mode**: Directional blows along the GameObject's forward axis everywhere; Spherical blows outward from the
  GameObject and fades to nothing at **Radius**.
- **Main**: the wind strength. **Turbulence** adds to it in the leaf flutter, and a directional zone's turbulence
  flutters leaves even with Main at 0.
- **Pulse Magnitude** and **Pulse Frequency**: gusts that raise the strength by up to the magnitude at that frequency.

**Gust Wavelength** (Additional Wind Zone Data) is the distance between gust fronts: a gust travels along the wind
instead of hitting every tree at once. The Scene view draws the fronts of a directional zone.

The strongest directional zone and the four strongest spherical zones blow; any other zone is ignored. The choice and the
wind are the same for every camera.

## Wind materials

The Wind group of a Surface material:

- **Trunk Bend** and **Trunk Height**: the object leans away from the wind about its pivot (the object's origin) by Trunk
  Bend meters at Trunk Height above the pivot per unit of wind, growing with the square of the height. A leaning vertex
  keeps its distance to the pivot, so the object does not stretch.
- **Branch Amplitude** and **Branch Frequency**: branches swing along the wind. Vertex color R weights the swing and G
  offsets its phase, so neighboring branches move apart.
- **Leaf Amplitude** and **Leaf Frequency**: leaves flutter along their normal with the turbulence plus the wind
  strength, weighted by vertex color B.
- **Max Displacement**: no vertex moves farther than this (meters, 0 or more). A negative or non-finite value is an
  error: applying it raises, a Mesh Component with the material stops drawing until it is corrected, and the Render
  Pipeline Wizard lists the material. Mesh components grow their world culling bounds by it, at any scale.

Paint vertex colors black on the trunk and the root of each branch, and toward white at branch tips and leaves. Place the
object's pivot at the base of the trunk.

Every pass bends the mesh alike: depth, shadows, the GBuffer, forward, translucent stages and motion vectors, which use
the previous frame's wind so moving foliage reprojects correctly. A MeshComponent whose material has wind draws motion
vectors even when its motion setting is Camera.

Limits:

- Do not mark wind objects **Batching Static**: static batching moves meshes into world space and loses their pivot. The
  Render Pipeline Wizard finds and clears the flag.
- Lights with cached shadows (Shadow Update Mode On Enable or On Demand) keep the shape the foliage had when the shadow
  rendered. Use Every Frame for lights over foliage; the sun always renders every frame.
- Normals keep their undeformed direction.
- Ray-traced ambient occlusion, Scene-view picking and the selection outline see the undeformed mesh.
- MeshRenderer components keep their mesh bounds; give them room or use MeshComponent. Set their Motion Vectors mode
  to Per Object Motion (`MotionVectorGenerationMode.Object`): Unity does not emit per-frame wind motion from the
  material's `AlwaysRenderMotionVectors` tag alone in Camera mode.
- The wind clock restarts every 4096 seconds, one visible step.
- LayeredSurface, Hair and Shader Graph materials have no wind.

Verification state: see [FeatureStatus](../Project/Status/FeatureStatus.md).
