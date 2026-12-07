// Depth pass

#ifndef INFINITY_DEPTH_PASS_INCLUDED
#define INFINITY_DEPTH_PASS_INCLUDED

// Depth-only entries of the shadow, depth prepass and translucent depth passes. The geometry component places shadow
// casters with the slice's bias (INFINITY_PASS_SHADOW); an alpha-clipped surface evaluates only its coverage stage.

Varyings SurfaceVertex(Attributes input)
{
    return GeometryVertex(input);
}

float4 SurfaceFragment(Varyings input, bool frontFace : SV_IsFrontFace) : SV_Target
{
    SurfaceGeometry geometry = GeometryFragment(input, frontFace);
    ApplyLODDither(geometry.positionSS);
#if defined(_ALPHATEST_ON)
    clip(SurfaceCoverage(geometry) - SURFACE_ALPHA_CUTOFF);
#endif
    return 0;
}

#endif
