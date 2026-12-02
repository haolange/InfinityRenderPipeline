// Indirect composition

#ifndef INFINITY_INDIRECT_COMPOSITION
#define INFINITY_INDIRECT_COMPOSITION

#include "SphericalHarmonic.hlsl"
#include "ViewUniform.hlsl"

// Diffuse irradiance a surface receives indirectly: the baked source SampleBakedLighting found (alpha 1), else the dynamic
// sky modulated by the active SkyLight. The geometry draw and forward shading both read it here.
float3 IndirectIrradiance(float4 bakedDiffuse, float3 normalWS, StructuredBuffer<float4> skySH)
{
    return bakedDiffuse.a > 0
        ? bakedDiffuse.rgb
        : EvaluateSH2Irradiance(RotateSkyDirection(normalWS), skySH) * SkyLightDiffuseScale();
}

// SSGI replaces the occluded indirect diffuse by its confidence (alpha). Its radiance is premultiplied and already lit, so
// it is not occluded again; only the diffuse color scales it.
float3 ReplaceIndirectDiffuse(float3 indirectDiffuse, float3 diffuseColor, float4 ssgi)
{
    return indirectDiffuse * (1 - saturate(ssgi.a)) + diffuseColor * ssgi.rgb;
}

// SSR replaces the environment specular by its directional occlusion (confOcc.y >= confOcc.x) and adds its premultiplied
// reflected radiance scaled by the environment BRDF.
float3 ReplaceEnvironmentSpecular(float3 environmentSpecular, float3 environmentBRDF, float3 ssrRadiance, float2 ssrConfOcc)
{
    return environmentSpecular * (1.0 - saturate(max(ssrConfOcc.x, ssrConfOcc.y))) + ssrRadiance * environmentBRDF;
}

// Lagarde and de Rousiers 2014 roughness-aware specular occlusion from diffuse AO and view angle.
float ComputeSpecularOcclusionLagarde(float diffuseOcclusion, float roughness, float NdotV)
{
    float ao = saturate(diffuseOcclusion);
    return saturate(pow(max(saturate(NdotV) + ao, 1e-4), exp2(-16.0 * saturate(roughness) - 1.0)) - 1.0 + ao);
}

#endif
