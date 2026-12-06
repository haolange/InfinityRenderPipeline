// Emissive pass

#ifndef INFINITY_EMISSIVE_PASS_INCLUDED
#define INFINITY_EMISSIVE_PASS_INCLUDED

// RasterEmissivePass: a deferred pixel's emission, added after deferred shading (Blend One One, deferred stencil bit).

Varyings SurfaceVertex(Attributes input)
{
    return GeometryVertex(input);
}

float4 SurfaceFragment(Varyings input, bool frontFace : SV_IsFrontFace) : SV_Target
{
    SurfaceGeometry geometry = GeometryFragment(input, frontFace);
    ApplyLODDither(geometry.positionSS);
    return float4(EvaluateSurface(geometry).emission, 0);
}

#endif
