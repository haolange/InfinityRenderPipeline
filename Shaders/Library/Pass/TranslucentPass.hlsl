// Translucent pass

#ifndef INFINITY_TRANSLUCENT_PASS_INCLUDED
#define INFINITY_TRANSLUCENT_PASS_INCLUDED

#include "TranslucentShading.hlsl"

// The composed entry of the T0, T1 and T2 stages: the surface component and its alpha clip, then ShadeTranslucent.

Varyings SurfaceVertex(Attributes input)
{
    return GeometryVertex(input);
}

TranslucentFragmentOutput SurfaceFragment(Varyings input, bool frontFace : SV_IsFrontFace)
{
    SurfaceGeometry geometry = GeometryFragment(input, frontFace);
    SurfaceData surface = EvaluateSurface(geometry);
#if defined(_ALPHATEST_ON)
    clip(surface.coverage - SURFACE_ALPHA_CUTOFF);
#endif
    return ShadeTranslucent(geometry, surface, input.currentPositionCS, input.previousPositionCS);
}

#endif
