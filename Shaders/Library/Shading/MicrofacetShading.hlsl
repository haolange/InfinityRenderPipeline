// Microfacet shading

#ifndef INFINITY_MICROFACET_SHADING_INCLUDED
#define INFINITY_MICROFACET_SHADING_INCLUDED

#include "../BSDF/Fresnel.hlsl"
#include "../BSDF/Microfacet.hlsl"

// One microfacet interface prepared once per pixel: the reflectances and the roughness forms the light loop reads.
struct MicrofacetData
{
    float3 diffuseColor;
    float3 fresnel0;
    float3 fresnel90;
    // Clamped to [0.04, 1]: the representative-point light shapes and the prefiltered environment use it.
    float perceptualRoughness;
    float alpha;
    float alpha2;
};

// Metallic workflow: dielectric reflectance 0.08 * specularLevel, metals reflect their base color.
MicrofacetData PrepareMicrofacet(float3 baseColor, float metallic, float specularLevel, float roughness)
{
    MicrofacetData data;
    data.diffuseColor = baseColor * (1 - metallic);
    data.fresnel0 = lerp(specularLevel * 0.08, baseColor, metallic);
    data.fresnel90 = F90FromFresnel0(data.fresnel0);
    data.perceptualRoughness = clamp(roughness, 0.04, 1);
    data.alpha = pow2(data.perceptualRoughness);
    data.alpha2 = pow2(data.alpha);
    return data;
}

// A dielectric coat or lobe of the given roughness and reflectance at normal incidence.
MicrofacetData PrepareDielectric(float fresnel0, float roughness)
{
    MicrofacetData data;
    data.diffuseColor = 0;
    data.fresnel0 = fresnel0;
    data.fresnel90 = 1;
    data.perceptualRoughness = clamp(roughness, 0.04, 1);
    data.alpha = pow2(data.perceptualRoughness);
    data.alpha2 = pow2(data.alpha);
    return data;
}

// GGX specular with height-correlated Smith visibility and Schlick Fresnel; unclamped so HDR highlights keep their energy.
float3 EvaluateMicrofacetSpecular(MicrofacetData data, float3 N, float3 V, float3 L)
{
    BSDFContext context = InitBSDFContext(N, V, L);
    float NoL = saturate(context.NoL);
    float NoV = max(saturate(context.NoV), 1e-4);
    float distribution = D_GGX(context.NoH, data.alpha2);
    float visibility = Vis_SmithJointApprox(NoL, NoV, data.alpha2);
    return distribution * visibility * F_Schlick(data.fresnel0, data.fresnel90, context.LoH);
}

// Anisotropic GGX of the same interface with roughness alphaT along T and alphaB along B.
float3 EvaluateAnisotropicSpecular(MicrofacetData data, float3 N, float3 T, float3 B, float alphaT, float alphaB, float3 V, float3 L)
{
    float3 H = normalize(V + L);
    float NoL = saturate(dot(N, L));
    float NoV = max(saturate(dot(N, V)), 1e-4);
    float NoH = saturate(dot(N, H));
    float distribution = D_AnisotropicGGX(dot(T, H), dot(B, H), NoH, alphaT, alphaB);
    float visibility = Vis_AnisotropicSmithJoint(dot(T, V), dot(B, V), NoV, dot(T, L), dot(B, L), NoL, alphaT, alphaB);
    return distribution * visibility * F_Schlick(data.fresnel0, data.fresnel90, saturate(dot(L, H)));
}

#endif
