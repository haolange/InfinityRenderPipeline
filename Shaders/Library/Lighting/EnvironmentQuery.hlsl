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
// sky, specular radiance from captures, the local field and the sky. Screen-space signals are a separate layer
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

// Geometric normals select the receiving side of a wall. Material normals steer the reflection ray and bias the field lookup.
struct ReflectionReceiver
{
    float3 positionWS;
    float3 normalWS;
#if defined(INFINITY_BAKED_GLOBAL_ILLUMINATION)
    float3 fieldNormalWS;
    float3 viewWS;
    bool fieldResolved;
    GlobalIlluminationSample field;
#endif
};

ReflectionReceiver CreateReflectionReceiver(float3 positionWS, float3 normalWS, float3 fieldNormalWS, float3 viewWS)
{
    ReflectionReceiver receiver = (ReflectionReceiver)0;
    receiver.positionWS = positionWS;
    receiver.normalWS = normalWS;
#if defined(INFINITY_BAKED_GLOBAL_ILLUMINATION)
    receiver.fieldNormalWS = fieldNormalWS;
    receiver.viewWS = viewWS;
#endif
    return receiver;
}

ReflectionReceiver CreateBakedReflectionReceiver(BakedLighting baked, float3 normalWS, float3 fieldNormalWS, float3 viewWS)
{
    ReflectionReceiver receiver = CreateReflectionReceiver(baked.positionWS, normalWS, fieldNormalWS, viewWS);
#if defined(INFINITY_BAKED_GLOBAL_ILLUMINATION)
    // A lightmap takes precedence over the field in FetchBakedLighting, so it has not queried the field yet.
    receiver.fieldResolved = baked.source != BAKED_SOURCE_LIGHTMAP;
    receiver.field = baked.globalIllumination;
#endif
    return receiver;
}

float3 EnvironmentSpecular(inout ReflectionReceiver receiver, float3 reflectionWS, float perceptualRoughness, uint2 positionSS, float viewDepth)
{
    float weight = 0;
    float3 probes = 0;
    bool hasField = false;
    float3 localRadiance = 0;
    float localLuminance = 0;
#if defined(INFINITY_BAKED_GLOBAL_ILLUMINATION)
    // The last visible cube leaving the frustum must not change the source of the residual.
    if (g_ReflectionProbesEnabled != 0)
    {
        if (!receiver.fieldResolved)
        {
            SampleGlobalIllumination(receiver.positionWS, receiver.fieldNormalWS, receiver.viewWS, receiver.field);
            receiver.fieldResolved = true;
        }
        float4 luminanceMoments = 0.2126 * receiver.field.moments.red + 0.7152 * receiver.field.moments.green
            + 0.0722 * receiver.field.moments.blue;
        localLuminance = ReflectionReference(luminanceMoments, reflectionWS);
        hasField = TryEvaluateFieldRadiance(receiver.field, reflectionWS, localRadiance);
    }
#endif
#if defined(INFINITY_REFLECTION_PROBES)
    probes = EvaluateReflectionProbes(receiver.positionWS, receiver.normalWS, reflectionWS, perceptualRoughness,
        positionSS, viewDepth, hasField, localLuminance, weight);
    if (weight >= 1.0)
        return probes;
#endif
    if (hasField)
        return probes + localRadiance * (1.0 - weight);
    return probes + SkySpecular(reflectionWS, perceptualRoughness) * (1.0 - weight);
}

#endif
