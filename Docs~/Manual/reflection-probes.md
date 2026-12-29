# Reflection probes

Unity's **Reflection Probe** component (Baked, Custom or Realtime) works unchanged. InfinityRP keeps the probes in a
cluster list of their own and blends them per pixel in deferred, forward and translucent shading:

- **Priority**: probes are sorted by **Importance** (higher first), then by volume (smaller first). A pixel takes
  probes front to back until their weights reach 1.
  启用反射探针和 Global Illumination 后，未覆盖部分由接收点所在光场提供低频反射。没有光场数据时使用天空。需要清晰倒影的区域仍需反射捕获或 SSR。
- **Influence**: the probe box (with **Blend Distance** as a fade band) or, with *Infinity Additional Reflection Probe
  Data* → Influence, a sphere of **Sphere Radius** (0 = the largest half extent of the box) or an **Oriented Box** that
  follows the probe's rotation.
- **Box Projection** corrects the reflection against the probe box. *Infinity Additional Reflection Probe Data* can set an
  independent **Projection Proxy** (box or sphere) and a custom capture origin.

Probe cubes are GGX-filtered into one atlas whose face size and slot count are on the RP Asset (**Reflection Probe
Resolution**, **Max Reflection Probes**; 0 disables probes). A baked or custom cube is filtered once when its contents or sampling format changes; a
realtime probe is filtered every frame it is visible. When more probes are visible than the atlas has slots, the lowest
priority ones are skipped.

Probe captures render with the RP Asset's reflection-probe Frame Settings (no SSR, SSGI, AO or contact shadows by
default) and store HDR radiance without exposure or tonemapping.

## Raster reflection volumes

A **Raster Reflection Volume** (*Add Component > InfinityRenderer > Raster Reflection Volume*) places one cube in a box you
draw yourself, for reflections a probe list cannot express: a room-shaped reflection, a hand-made cube, an effect shaped
by its own shader. The GameObject's transform is the volume: its unit cube mesh scaled and rotated by the transform.

- **Cubemap** and **Intensity**: the cube it reflects. It is filtered into the probe atlas like a baked probe; a cube
  render texture is refiltered every frame.
- **Shape**: the box, or the largest sphere inside it. **Blend Distance** (meters) fades the reflection inside the border.
- **Projection Proxy** and **Custom Capture Origin**: the same parallax correction as a probe; Auto projects onto the
  whole box or sphere, and a sphere proxy with radius 0 takes the sphere inside the box. The Scene view draws the
  influence, the fade band and the proxy, with handles for the proxy and origin.
- **Draw Order**: a higher order draws over a lower one.
- The renderer's material uses `InfinityPipeline/RasterReflection` (or a shader with a `RasterReflectionPass` built on it).

Volumes draw after the GBuffer and before deferred lighting. Deferred and forward surfaces put the volume's reflection
over the probes and the sky; translucent surfaces do not read volumes. Each volume with a cube keeps one atlas slot while
it is enabled, counted against **Max Reflection Probes**; when every slot is in use the volume draws nothing and the
Editor warns.

Verification state: see [FeatureStatus](../Project/Status/FeatureStatus.md).
