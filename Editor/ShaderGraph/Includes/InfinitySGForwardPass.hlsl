#ifndef INFINITY_SG_FORWARD_PASS
#define INFINITY_SG_FORWARD_PASS
#include "Packages/com.infinity.render-pipeline/Shaders/Library/Pass/ForwardShading.hlsl"
#include "Packages/com.infinity.render-pipeline/Shaders/Library/Pass/SurfaceDecals.hlsl"
// RasterForwardPass of an Infinity Lit graph on the Forward route: the graph's Standard surface with its decals, shaded
// by the composed passes' ShadeForward.
ForwardFragmentOutput frag(PackedVaryings packedInput)
{
    Varyings input = UnpackVaryings(packedInput);
    UNITY_SETUP_INSTANCE_ID(input);
    SurfaceGeometry geometry = InfinitySGGeometry(input);
    ApplyLODDither(geometry.positionSS);
    SurfaceData surface = InfinitySGSurfaceData(EvaluateInfinitySurface(input), geometry);
    ApplySurfaceDecals(geometry, surface);
    return ShadeForward(geometry, surface);
}
#endif
