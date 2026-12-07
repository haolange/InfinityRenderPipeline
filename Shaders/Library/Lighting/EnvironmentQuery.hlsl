// Environment query

#ifndef INFINITY_ENVIRONMENT_QUERY_INCLUDED
#define INFINITY_ENVIRONMENT_QUERY_INCLUDED

#include "../Common.hlsl"
#include "../SphericalHarmonic.hlsl"
#include "../AtmosphereCommon.hlsl"
#include "../ViewUniform.hlsl"
#include "BakedLighting.hlsl"
#include "ReflectionProbes.hlsl"

// The indirect light a shading model may ask for along any direction: diffuse irradiance from the baked source or the
// sky, specular radiance from the reflection probes and the sky. Screen-space signals are a separate layer
// (ScreenSpaceLighting.hlsl). Every reader declares the sky here, once.

// AtmosphericLUTPass: the sky's diffuse SH (9 float4) and its GGX-prefiltered cube array (6 slices, mip m holds
// roughness m / (mipCount - 1)).
StructuredBuffer<float4> _AtmosphereSkySH;
Texture2DArray<float4> _AtmosphereGGXPrefilter;

// Sky irradiance for a normal, rotated and scaled by the active SkyLight.
float3 SkyIrradiance(float3 normalWS)
{
    return EvaluateSH2Irradiance(RotateSkyDirection(normalWS), _AtmosphereSkySH) * SkyLightDiffuseScale();
}

// Sky radiance along a direction for a GGX lobe of perceptual roughness; the mip count is the texture's own.
float3 SkySpecular(float3 directionWS, float perceptualRoughness)
{
    uint width, height, slices, mipCount;
    _AtmosphereGGXPrefilter.GetDimensions(0, width, height, slices, mipCount);
    float lod = saturate(perceptualRoughness) * (mipCount - 1);
    return SampleCubemapArraySeamless(_AtmosphereGGXPrefilter, 0, RotateSkyDirection(directionWS), lod) * SkyLightSpecularScale();
}

// Indirect diffuse irradiance for a normal: the surface's baked source, else the sky.
float3 EnvironmentIrradiance(BakedLighting baked, float3 normalWS)
{
    return HasBakedLighting(baked) ? EvaluateBakedIrradiance(baked, normalWS) : SkyIrradiance(normalWS);
}

// Specular radiance along a reflection direction: the probes reaching the pixel in priority order, the sky for the rest.
float3 EnvironmentSpecular(float3 positionWS, float3 reflectionWS, float perceptualRoughness, uint2 positionSS, float viewDepth)
{
    return BlendReflectionProbesWithSky(positionWS, reflectionWS, perceptualRoughness, positionSS, viewDepth, SkySpecular(reflectionWS, perceptualRoughness));
}

#endif
