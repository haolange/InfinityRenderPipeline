#ifndef INFINITY_SG_TRANSLUCENT_PASS
#define INFINITY_SG_TRANSLUCENT_PASS
#include "Packages/com.infinity.render-pipeline/Shaders/Library/Pass/TranslucentShading.hlsl"
// Lit translucent stages T0, T1 and T2 of an Infinity Lit graph: the graph's Standard surface shaded by the composed
// passes' ShadeTranslucent (premultiplied: coverage from Alpha, no refraction share).
TranslucentFragmentOutput frag(PackedVaryings packedInput)
{
    Varyings input = UnpackVaryings(packedInput);
    UNITY_SETUP_INSTANCE_ID(input);
    SurfaceGeometry geometry = InfinitySGGeometry(input);
    SurfaceData surface = InfinitySGSurfaceData(EvaluateInfinitySurface(input), geometry);
    float4 currentClip, previousClip;
    InfinityMotionClip(geometry.positionWS, currentClip, previousClip);
    return ShadeTranslucent(geometry, surface, currentClip, previousClip);
}
#endif
