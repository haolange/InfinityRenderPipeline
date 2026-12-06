// Forward pass

#ifndef INFINITY_FORWARD_PASS_INCLUDED
#define INFINITY_FORWARD_PASS_INCLUDED

#include "ForwardShading.hlsl"
#include "SurfaceDecals.hlsl"

// The composed RasterForwardPass entry: the surface component, its alpha clip and the decals, then ShadeForward.

Varyings SurfaceVertex(Attributes input)
{
    return GeometryVertex(input);
}

ForwardFragmentOutput SurfaceFragment(Varyings input, bool frontFace : SV_IsFrontFace)
{
    SurfaceGeometry geometry = GeometryFragment(input, frontFace);
    ApplyLODDither(geometry.positionSS);
    SurfaceData surface = EvaluateSurface(geometry);
#if defined(_ALPHATEST_ON)
    clip(surface.coverage - SURFACE_ALPHA_CUTOFF);
#endif
    ApplySurfaceDecals(geometry, surface);
    return ShadeForward(geometry, surface);
}

#endif
