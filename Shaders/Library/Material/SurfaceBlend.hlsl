// Surface blend

#ifndef INFINITY_SURFACE_BLEND_INCLUDED
#define INFINITY_SURFACE_BLEND_INCLUDED

#include "../Common.hlsl"
#include "SurfaceData.hlsl"

// One blend of SurfaceData for every consumer that mixes surfaces: layered materials, terrain splats and decals. Each
// attribute blends linearly; the normal blends in world space and renormalizes.

SurfaceData BlendSurface(SurfaceData base, SurfaceData layer, float weight)
{
    SurfaceData surface = base;
    surface.baseColor = lerp(base.baseColor, layer.baseColor, weight);
    surface.metallic = lerp(base.metallic, layer.metallic, weight);
    surface.roughness = lerp(base.roughness, layer.roughness, weight);
    surface.specularLevel = lerp(base.specularLevel, layer.specularLevel, weight);
    surface.normalWS = normalize(lerp(base.normalWS, layer.normalWS, weight) + 1e-6);
    surface.occlusion = lerp(base.occlusion, layer.occlusion, weight);
    surface.emission = lerp(base.emission, layer.emission, weight);
    surface.coverage = lerp(base.coverage, layer.coverage, weight);
    surface.transmittance = lerp(base.transmittance, layer.transmittance, weight);
#if defined(_COATING)
    surface.coatMask = lerp(base.coatMask, layer.coatMask, weight);
    surface.coatRoughness = lerp(base.coatRoughness, layer.coatRoughness, weight);
#endif
#if defined(_SHEEN)
    surface.sheenColor = lerp(base.sheenColor, layer.sheenColor, weight);
    surface.sheenRoughness = lerp(base.sheenRoughness, layer.sheenRoughness, weight);
#endif
#if defined(_TRANSMISSION)
    surface.transmissionColor = lerp(base.transmissionColor, layer.transmissionColor, weight);
#endif
    return surface;
}

// Height-based blend weights (Mikkelsen-style height lerp): each layer's height raised by its weight, then a soft
// maximum over a transition band. weights and heights hold up to four layers; the result sums to 1.
float4 HeightBlendWeights(float4 weights, float4 heights, float transition)
{
    float4 lifted = heights + weights;
    float peak = max(max(lifted.x, lifted.y), max(lifted.z, lifted.w)) - max(transition, 1e-4);
    float4 blended = max(lifted - peak, 0) * step(1e-5, weights);
    return blended / max(dot(blended, 1), 1e-5);
}

// Reoriented normal mapping (Barré-Brisebois and Hill 2012): a detail normal on a base normal, both in tangent space.
float3 BlendNormalReoriented(float3 baseNormalTS, float3 detailNormalTS)
{
    float3 t = baseNormalTS + float3(0, 0, 1);
    float3 u = detailNormalTS * float3(-1, -1, 1);
    return normalize(t * dot(t, u) - u * t.z);
}

// Whiteout blend: cheaper, keeps the detail's slope at grazing base normals.
float3 BlendNormalWhiteout(float3 baseNormalTS, float3 detailNormalTS)
{
    return normalize(float3(baseNormalTS.xy + detailNormalTS.xy, baseNormalTS.z * detailNormalTS.z));
}

#endif
