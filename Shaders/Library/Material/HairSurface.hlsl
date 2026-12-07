// Hair surface

#ifndef INFINITY_HAIR_SURFACE_INCLUDED
#define INFINITY_HAIR_SURFACE_INCLUDED

#include "SurfaceData.hlsl"
#include "../Geometry/SurfaceGeometry.hlsl"

// The surface component of InfinityPipeline/Hair: strand cards whose fiber runs along the mesh tangent or bitangent
// (_FiberDirection), or along a tangent-space flow map (_FLOWMAP, RG). Coverage is the base map alpha, usually alpha
// clipped.
#define SURFACE_ALPHA_CUTOFF _AlphaCutoff

float2 HairSurfaceUV(SurfaceGeometry geometry)
{
    return geometry.uv0 * _BaseMap_ST.xy + _BaseMap_ST.zw;
}

float SurfaceCoverage(SurfaceGeometry geometry)
{
    return InfinitySampleSurface2D(_BaseMap, sampler_BaseMap, HairSurfaceUV(geometry)).a * _BaseColor.a;
}

SurfaceData EvaluateSurface(SurfaceGeometry geometry)
{
    float2 uv = HairSurfaceUV(geometry);
    float4 base = InfinitySampleSurface2D(_BaseMap, sampler_BaseMap, uv) * _BaseColor;
    SurfaceData surface = InitSurfaceData(geometry.normalWS);
    surface.baseColor = base.rgb;
    surface.coverage = base.a;
    surface.roughness = _Roughness;
    surface.specularLevel = _SpecularLevel;
    surface.fiberTangentWS = _FiberDirection < 0.5 ? geometry.tangentWS : geometry.bitangentWS;
#if defined(_FLOWMAP)
    float2 flow = InfinitySampleSurface2D(_FlowMap, sampler_FlowMap, uv).rg * 2 - 1;
    // A mid-grey sample has no direction (128/255 decodes to about 0.004 per channel): the fiber keeps the mesh direction.
    if (dot(flow, flow) > 1e-4)
    {
        surface.fiberTangentWS = TangentToWorldNormal(geometry, float3(flow, 0));
    }
#endif
    surface.fiberShift = _FiberShift;
    surface.fiberScatter = _FiberScatter;
    surface.fiberTransmission = _FiberTransmission;
    return surface;
}

#endif
