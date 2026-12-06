#ifndef INFINITY_SG_GBUFFER_PASS
#define INFINITY_SG_GBUFFER_PASS
#include "Packages/com.infinity.render-pipeline/Shaders/Library/Pass/GBufferShading.hlsl"
#include "Packages/com.infinity.render-pipeline/Shaders/Library/Pass/SurfaceDecals.hlsl"
// RasterGBufferPass of an Infinity Lit graph: the graph's Standard surface with its decals, shaded by the composed
// passes' ShadeGBuffer (surface proxy, indirect diffuse into Scene Color, sideband).
GBufferFragmentOutput frag(PackedVaryings packedInput)
{
    Varyings input = UnpackVaryings(packedInput);
    UNITY_SETUP_INSTANCE_ID(input);
    SurfaceGeometry geometry = InfinitySGGeometry(input);
    ApplyLODDither(geometry.positionSS);
    SurfaceData surface = InfinitySGSurfaceData(EvaluateInfinitySurface(input), geometry);
    ApplySurfaceDecals(geometry, surface);
    return ShadeGBuffer(geometry, surface);
}
#endif
