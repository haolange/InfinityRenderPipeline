// Standard surface

#ifndef INFINITY_STANDARD_SURFACE_INCLUDED
#define INFINITY_STANDARD_SURFACE_INCLUDED

#include "SurfaceData.hlsl"
#include "../Geometry/SurfaceGeometry.hlsl"

// The surface component of InfinityPipeline/Surface. Its parameters are declared by the composed material block
// (Shaders/Composition/Surface.infinityshaderlib); every map reads the base map's scale and offset. Mask map: R metallic,
// G occlusion, A roughness, each scaling its parameter.
#define SURFACE_ALPHA_CUTOFF _AlphaCutoff

float2 StandardSurfaceUV(SurfaceGeometry geometry)
{
    return geometry.uv0 * _BaseMap_ST.xy + _BaseMap_ST.zw;
}

// The coverage stage of depth-only passes: base color alpha times base map alpha.
float SurfaceCoverage(SurfaceGeometry geometry)
{
    return InfinitySampleSurface2D(_BaseMap, sampler_BaseMap, StandardSurfaceUV(geometry)).a * _BaseColor.a;
}

#if defined(_SUBSURFACE_PREINTEGRATED)
// Curvature (1 / radius) from the screen derivatives of the interpolated normal and position: smooth across the mesh,
// independent of the normal map.
float StandardSurfaceCurvature(SurfaceGeometry geometry)
{
    return length(fwidth(geometry.normalWS)) / max(length(fwidth(geometry.positionWS)), 1e-6);
}
#endif

SurfaceData EvaluateSurface(SurfaceGeometry geometry)
{
    float2 uv = StandardSurfaceUV(geometry);
    float4 base = InfinitySampleSurface2D(_BaseMap, sampler_BaseMap, uv) * _BaseColor;

    SurfaceData surface = InitSurfaceData(geometry.normalWS);
    surface.baseColor = base.rgb;
    surface.coverage = base.a;
    surface.metallic = _Metallic;
    surface.roughness = _Roughness;
    surface.specularLevel = _SpecularLevel;
    surface.emission = _EmissionColor.rgb;
    surface.transmittance = _Transmittance;
#if defined(_MASKMAP)
    float4 mask = InfinitySampleSurface2D(_MaskMap, sampler_MaskMap, uv);
    surface.metallic *= mask.r;
    surface.occlusion = mask.g;
    surface.roughness *= mask.a;
#endif
#if defined(_OCCLUSIONMAP)
    surface.occlusion *= lerp(1, InfinitySampleSurface2D(_OcclusionMap, sampler_OcclusionMap, uv).g, _OcclusionStrength);
#endif
#if defined(_NORMALMAP)
    float3 normalTS = UnpackNormalScale(InfinitySampleSurface2D(_NormalMap, sampler_NormalMap, uv), _NormalScale);
    surface.normalWS = TangentToWorldNormal(geometry, normalTS);
#endif
#if defined(_EMISSIONMAP)
    surface.emission *= InfinitySampleSurface2D(_EmissionMap, sampler_EmissionMap, uv).rgb;
#endif
#if defined(_ANISOTROPY)
    surface.anisotropy = _Anisotropy;
    surface.tangentWS = geometry.tangentWS;
#endif
#if defined(_COATING)
    surface.coatMask = _CoatMask;
    surface.coatRoughness = _CoatRoughness;
#endif
#if defined(_SHEEN)
    surface.sheenColor = _SheenColor.rgb;
    surface.sheenRoughness = _SheenRoughness;
#endif
#if defined(_SUBSURFACE_SCREENSPACE) || defined(_SUBSURFACE_PREINTEGRATED)
    // The material stores the asset's profile slot 0..14; the sideband and the shading read 1..15.
    surface.diffusionProfile = (uint)_DiffusionProfileIndex + 1u;
#endif
#if defined(_SUBSURFACE_PREINTEGRATED)
    surface.curvature = StandardSurfaceCurvature(geometry) * _CurvatureScale;
#endif
#if defined(_TRANSMISSION)
    surface.transmissionColor = _TransmissionColor.rgb;
#endif
#if defined(_MULTILOBE)
    surface.secondLobeRoughnessScale = _SecondLobeRoughnessScale;
    surface.secondLobeMix = _SecondLobeMix;
#endif
#if defined(_IRIDESCENCE)
    surface.iridescence = _Iridescence;
    surface.iridescenceThickness = _IridescenceThickness;
#endif
    return surface;
}

#endif
