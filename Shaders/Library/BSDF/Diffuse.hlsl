// Diffuse

#ifndef INFINITY_BSDF_DIFFUSE_INCLUDED
#define INFINITY_BSDF_DIFFUSE_INCLUDED

#include "../Common.hlsl"
#include "Fresnel.hlsl"

float3 Diffuse_Lambert(float3 diffuseColor)
{
    return diffuseColor * Inv_Pi;
}

float Diffuse_Burley_NoPi(float LoH, float NoL, float NoV, float perceptualRoughness)
{
    float F90 = 0.5 + 2 * pow2(LoH) * perceptualRoughness;
    float viewScatter = F_Schlick(1, F90, NoL);
    float lightScatter = F_Schlick(1, F90, NoV);
    return viewScatter * lightScatter;
}

float3 Diffuse_Burley(float LoH, float NoL, float NoV, float perceptualRoughness, float3 diffuseColor)
{
    return Diffuse_Burley_NoPi(LoH, NoL, NoV, perceptualRoughness) * (diffuseColor * Inv_Pi);
}

// Burley diffuse renormalized to conserve energy with a microfacet specular (Lagarde 2014).
float Diffuse_RenormalizeBurley_NoPi(float LoH, float NoL, float NoV, float perceptualRoughness)
{
    float energyBias = lerp(0, 0.5, perceptualRoughness);
    float energyFactor = lerp(1, 1 / 0.662, perceptualRoughness);
    float F90 = energyBias + 2 * pow2(LoH) * perceptualRoughness;
    float lightScatter = F_Schlick(1, F90, NoL);
    float viewScatter = F_Schlick(1, F90, NoV);
    return lightScatter * viewScatter * energyFactor;
}

float3 Diffuse_RenormalizeBurley(float LoH, float NoL, float NoV, float perceptualRoughness, float3 diffuseColor)
{
    return Diffuse_RenormalizeBurley_NoPi(LoH, NoL, NoV, perceptualRoughness) * (diffuseColor * Inv_Pi);
}

float Diffuse_OrenNayar_NoPi(float VoH, float NoL, float NoV, float perceptualRoughness)
{
    float alpha2 = pow4(perceptualRoughness);
    float VoL = 2 * VoH * VoH - 1;
    float cosine = VoL - NoV * NoL;
    float c1 = 1 - 0.5 * alpha2 / (alpha2 + 0.33);
    float c2 = 0.45 * alpha2 / (alpha2 + 0.09) * cosine * (cosine >= 0 ? rcp(max(NoL, NoV)) : 1);
    return (c1 + c2) * (1 + perceptualRoughness * 0.5);
}

float3 Diffuse_OrenNayar(float VoH, float NoL, float NoV, float perceptualRoughness, float3 diffuseColor)
{
    return Diffuse_OrenNayar_NoPi(VoH, NoL, NoV, perceptualRoughness) * (diffuseColor * Inv_Pi);
}

// Energy-conserving wrapped cosine: light reaches wrap past the terminator and the integral over the sphere stays one.
float WrappedCosine(float NoL, float wrap)
{
    return saturate((NoL + wrap) / pow2(1 + wrap));
}

#endif
