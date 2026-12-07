// GBuffer pass

#ifndef INFINITY_GBUFFER_PASS_INCLUDED
#define INFINITY_GBUFFER_PASS_INCLUDED

#include "GBufferShading.hlsl"
#include "SurfaceDecals.hlsl"

// The composed RasterGBufferPass entry: the surface component, its alpha clip and the decals, then ShadeGBuffer.

Varyings SurfaceVertex(Attributes input)
{
    return GeometryVertex(input);
}

GBufferFragmentOutput SurfaceFragment(Varyings input, bool frontFace : SV_IsFrontFace)
{
    SurfaceGeometry geometry = GeometryFragment(input, frontFace);
    ApplyLODDither(geometry.positionSS);
    SurfaceData surface = EvaluateSurface(geometry);
#if defined(_ALPHATEST_ON)
    clip(surface.coverage - SURFACE_ALPHA_CUTOFF);
#endif
    ApplySurfaceDecals(geometry, surface);
    return ShadeGBuffer(geometry, surface);
}

#endif
