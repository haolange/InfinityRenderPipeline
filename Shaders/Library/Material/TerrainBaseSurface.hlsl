// Terrain base surface

#ifndef INFINITY_TERRAIN_BASE_SURFACE_INCLUDED
#define INFINITY_TERRAIN_BASE_SURFACE_INCLUDED

#include "SurfaceData.hlsl"
#include "../Geometry/SurfaceGeometry.hlsl"

// The distant terrain surface the engine draws past the basemap distance: the basemaps TerrainLitBasemapGen rendered,
// _MainTex (albedo, smoothness in alpha) and _MetallicTex (R metallic, G occlusion).
#define SURFACE_ALPHA_CUTOFF 0.5

Texture2D _MainTex;
SamplerState sampler_MainTex;
Texture2D _MetallicTex;
SamplerState sampler_MetallicTex;
Texture2D _TerrainHolesTexture;
SamplerState sampler_TerrainHolesTexture;

float SurfaceCoverage(SurfaceGeometry geometry)
{
    return _TerrainHolesTexture.Sample(sampler_TerrainHolesTexture, geometry.uv0).r;
}

SurfaceData EvaluateSurface(SurfaceGeometry geometry)
{
    float4 albedoSmoothness = InfinitySampleSurface2D(_MainTex, sampler_MainTex, geometry.uv0);
    float2 metallicOcclusion = InfinitySampleSurface2D(_MetallicTex, sampler_MetallicTex, geometry.uv0).rg;
    SurfaceData surface = InitSurfaceData(geometry.normalWS);
    surface.baseColor = albedoSmoothness.rgb;
    surface.roughness = 1 - albedoSmoothness.a;
    surface.metallic = metallicOcclusion.r;
    surface.occlusion = metallicOcclusion.g;
#if defined(_ALPHATEST_ON)
    surface.coverage = SurfaceCoverage(geometry);
#endif
    return surface;
}

#endif
