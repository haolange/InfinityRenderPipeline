// Indirect composition

#ifndef INFINITY_INDIRECT_COMPOSITION
#define INFINITY_INDIRECT_COMPOSITION

#include "SphericalHarmonic.hlsl"

// Diffuse irradiance a surface receives indirectly: the baked source SampleBakedLighting found (alpha 1), else the dynamic
// sky. The geometry draw and forward shading both read it here, so a dynamic GI source replaces this one function.
float3 IndirectIrradiance(float4 bakedDiffuse, float3 normalWS, StructuredBuffer<float4> skySH)
{
    return bakedDiffuse.a > 0 ? bakedDiffuse.rgb : EvaluateSH2Irradiance(normalWS, skySH);
}

// SSGI replaces the occluded indirect diffuse by its confidence (alpha). Its radiance is premultiplied and already lit, so
// it is not occluded again; only the diffuse color scales it.
float3 ReplaceIndirectDiffuse(float3 indirectDiffuse, float3 diffuseColor, float4 ssgi)
{
    return indirectDiffuse * (1 - saturate(ssgi.a)) + diffuseColor * ssgi.rgb;
}

// SSR replaces the environment specular by its edge fade (alpha). Its radiance is premultiplied; the environment BRDF turns
// it into reflected light.
float3 ReplaceEnvironmentSpecular(float3 environmentSpecular, float3 environmentBRDF, float4 ssr)
{
    return environmentSpecular * (1 - saturate(ssr.a)) + ssr.rgb * environmentBRDF;
}

// Matches InfinityTech.Rendering.Volume.ESpecularOcclusionMode.
#define SPECULAR_OCCLUSION_NONE 0
#define SPECULAR_OCCLUSION_ROUGHNESS_AWARE 1
#define SPECULAR_OCCLUSION_BENT_NORMAL 2

// Lagarde and de Rousiers 2014 roughness-aware specular occlusion from diffuse AO and view angle.
float ComputeSpecularOcclusionLagarde(float diffuseOcclusion, float roughness, float NdotV)
{
    float ao = saturate(diffuseOcclusion);
    return saturate(pow(max(saturate(NdotV) + ao, 1e-4), exp2(-16.0 * saturate(roughness) - 1.0)) - 1.0 + ao);
}

// Spherical cap cone-cone intersection ratio (Oat and Sander 2007 / Jimenez 2016) without UB-order smoothstep.
float SpecularConeOverlap(float reflectionAngle, float visibilityAngle, float angleBetween)
{
    float angleMin = abs(reflectionAngle - visibilityAngle);
    float angleMax = reflectionAngle + visibilityAngle;
    float t = saturate((angleBetween - angleMin) / max(angleMax - angleMin, 1e-4));
    float intersection = 1.0 - t * t * (3.0 - 2.0 * t);
    float visibilityCap = 1.0 - cos(visibilityAngle);
    float reflectionCap = max(1.0 - cos(reflectionAngle), 1e-4);
    return intersection * saturate(visibilityCap / reflectionCap);
}

// Directional specular occlusion from world-space bent normal and diffuse AO cone aperture.
// Normalizes against an unoccluded upper hemisphere around normalWS so diffuseOcclusion == 1 stays 1.
float ComputeSpecularOcclusionBentNormal(float diffuseOcclusion, float roughness, float3 normalWS, float3 bentNormalWS, float3 reflectionWS)
{
    float ao = saturate(diffuseOcclusion);
    if (ao >= 0.999)
    {
        return 1.0;
    }
    if (ao <= 0.0)
    {
        return 0.0;
    }
    float roughnessClamped = saturate(roughness);
    float reflectionAngle = max(roughnessClamped * roughnessClamped * 1.5707963, 0.03);
    float visibilityAngle = acos(saturate(1.0 - ao));
    float angleToBent = acos(clamp(dot(reflectionWS, bentNormalWS), -1.0, 1.0));
    float overlap = SpecularConeOverlap(reflectionAngle, visibilityAngle, angleToBent);
    float angleToNormal = acos(clamp(dot(reflectionWS, normalWS), 0.0, 1.0));
    float unoccludedOverlap = max(SpecularConeOverlap(reflectionAngle, 1.5707963, angleToNormal), 0.25);
    return saturate(overlap / unoccludedOverlap);
}

float ComputeSpecularOcclusion(int mode, float diffuseOcclusion, float roughness, float NdotV, float3 normalWS, float3 bentNormalWS, float3 reflectionWS, bool hasBentNormal)
{
    if (mode == SPECULAR_OCCLUSION_NONE)
    {
        return 1.0;
    }
    if (mode == SPECULAR_OCCLUSION_BENT_NORMAL && hasBentNormal)
    {
        return ComputeSpecularOcclusionBentNormal(diffuseOcclusion, roughness, normalWS, bentNormalWS, reflectionWS);
    }
    return ComputeSpecularOcclusionLagarde(diffuseOcclusion, roughness, NdotV);
}

#endif
