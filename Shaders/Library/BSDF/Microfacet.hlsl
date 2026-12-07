// Microfacet

#ifndef INFINITY_BSDF_MICROFACET_INCLUDED
#define INFINITY_BSDF_MICROFACET_INCLUDED

#include "../Common.hlsl"

// Cosines of one light and view configuration. NoH and VoH come from N.L, N.V and V.L without normalizing H.
struct BSDFContext
{
    float NoL;
    float NoV;
    float NoH;
    float LoH;
    float VoL;
    float VoH;
};

BSDFContext InitBSDFContext(float3 N, float3 V, float3 L)
{
    BSDFContext context;
    context.NoL = dot(N, L);
    context.NoV = dot(N, V);
    context.VoL = dot(V, L);
    float invLengthH = rsqrt(2 + 2 * context.VoL);
    context.NoH = saturate((context.NoL + context.NoV) * invLengthH);
    context.VoH = saturate(invLengthH + invLengthH * context.VoL);
    context.LoH = context.VoH;
    return context;
}

// Distribution

float D_GGX_NoPi(float NoH, float alpha2)
{
    float d = (NoH * alpha2 - NoH) * NoH + 1;
    return alpha2 / pow2(d);
}

float D_GGX(float NoH, float alpha2)
{
    return Inv_Pi * D_GGX_NoPi(NoH, alpha2);
}

float D_Beckmann_NoPi(float NoH, float alpha)
{
    float alpha2 = pow2(alpha);
    float NoH2 = max(pow2(NoH), 1e-6);
    return exp((NoH2 - 1) / (alpha2 * NoH2)) / (alpha2 * NoH2 * NoH2);
}

float D_Beckmann(float NoH, float alpha)
{
    return Inv_Pi * D_Beckmann_NoPi(NoH, alpha);
}

// Anisotropic GGX with roughness alphaT along the tangent and alphaB along the bitangent.
float D_AnisotropicGGX_NoPi(float ToH, float BoH, float NoH, float alphaT, float alphaB)
{
    float d = ToH * ToH / pow2(alphaT) + BoH * BoH / pow2(alphaB) + pow2(NoH);
    return rcp(alphaT * alphaB * pow2(d));
}

float D_AnisotropicGGX(float ToH, float BoH, float NoH, float alphaT, float alphaB)
{
    return Inv_Pi * D_AnisotropicGGX_NoPi(ToH, BoH, NoH, alphaT, alphaB);
}

// Visibility (G / (4 N.L N.V))

float Vis_Neumann(float NoL, float NoV)
{
    return rcp(4 * max(NoL, NoV));
}

float Vis_Kelemen(float VoH)
{
    return rcp(4 * VoH * VoH + 1e-5);
}

float Vis_Schlick(float NoL, float NoV, float alpha)
{
    float k = alpha * 0.5;
    float visibilityV = NoV / (NoV * (1 - k) + k);
    float visibilityL = NoL / (NoL * (1 - k) + k);
    return visibilityV * visibilityL;
}

// Height-correlated Smith approximation (Hammon 2017), the visibility of the shading models.
float Vis_SmithJointApprox(float NoL, float NoV, float alpha2)
{
    float alpha = sqrt(alpha2);
    float lambdaL = NoV * (NoL * (1 - alpha) + alpha);
    float lambdaV = NoL * (NoV * (1 - alpha) + alpha);
    return 0.5 * rcp(max(lambdaV + lambdaL, 1e-6));
}

// Exact height-correlated Smith GGX visibility.
float Vis_SmithJoint(float NoL, float NoV, float alpha2)
{
    float lambdaV = NoL * sqrt(NoV * (NoV - NoV * alpha2) + alpha2);
    float lambdaL = NoV * sqrt(NoL * (NoL - NoL * alpha2) + alpha2);
    return 0.5 * rcp(max(lambdaL + lambdaV, 1e-6));
}

float Vis_AnisotropicSmithJoint(float ToV, float BoV, float NoV, float ToL, float BoL, float NoL, float alphaT, float alphaB)
{
    float lambdaV = NoL * sqrt(pow2(alphaT * ToV) + pow2(alphaB * BoV) + pow2(NoV));
    float lambdaL = NoV * sqrt(pow2(alphaT * ToL) + pow2(alphaB * BoL) + pow2(NoL));
    return 0.5 * rcp(max(lambdaV + lambdaL, 1e-6));
}

// Anisotropy

// Tangent and bitangent roughness of an anisotropic lobe (Kulla and Conty 2017); anisotropy in [-1, 1].
void AnisotropicAlpha(float alpha, float anisotropy, out float alphaT, out float alphaB)
{
    alphaT = max(alpha * (1 + anisotropy), 1e-3);
    alphaB = max(alpha * (1 - anisotropy), 1e-3);
}

// Bent normal for image-based lighting of an anisotropic lobe: the normal leans toward the grain normal (McAuley 2015).
float3 AnisotropicReflectionNormal(float3 grainDirection, float3 N, float3 V, float anisotropy, float perceptualRoughness)
{
    float3 grainBitangent = cross(grainDirection, V);
    float3 grainNormal = cross(grainBitangent, grainDirection);
    float bend = abs(anisotropy) * saturate(5 * perceptualRoughness);
    return normalize(lerp(N, grainNormal, bend));
}

#endif
