// Unlit surface

#ifndef INFINITY_UNLIT_SURFACE_INCLUDED
#define INFINITY_UNLIT_SURFACE_INCLUDED

#include "SurfaceData.hlsl"
#include "../Geometry/SurfaceGeometry.hlsl"

// The surface component of InfinityPipeline/Unlit: base map times base color times vertex color, emitted as is.
#define SURFACE_ALPHA_CUTOFF _AlphaCutoff

float4 UnlitSurfaceColor(SurfaceGeometry geometry)
{
    float2 uv = geometry.uv0 * _BaseMap_ST.xy + _BaseMap_ST.zw;
    return InfinitySampleSurface2D(_BaseMap, sampler_BaseMap, uv) * _BaseColor * geometry.color;
}

float SurfaceCoverage(SurfaceGeometry geometry)
{
    return UnlitSurfaceColor(geometry).a;
}

SurfaceData EvaluateSurface(SurfaceGeometry geometry)
{
    float4 color = UnlitSurfaceColor(geometry);
    SurfaceData surface = InitSurfaceData(geometry.normalWS);
    surface.baseColor = 0;
    surface.emission = color.rgb;
    surface.coverage = color.a;
    return surface;
}

#endif
