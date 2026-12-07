// Surface shading model

#ifndef INFINITY_SURFACE_SHADING_INCLUDED
#define INFINITY_SURFACE_SHADING_INCLUDED
#if defined(INFINITY_SHADING_MODEL)
#error A program includes exactly one shading model.
#endif
#define INFINITY_SHADING_MODEL
// Decals and layer blends apply to this model's surfaces.
#define INFINITY_SHADING_RECEIVES_DECALS

#include "../Common.hlsl"
#include "../BSDF/Fresnel.hlsl"
#include "../BSDF/Diffuse.hlsl"
#include "../BSDF/Microfacet.hlsl"
#include "../BSDF/Sheen.hlsl"
#include "../BSDF/ThinFilm.hlsl"
#include "../BSDF/Transmission.hlsl"
#include "../GBufferPack.hlsl"
#include "../Material/SurfaceData.hlsl"
#include "../Lighting/LightSample.hlsl"
#include "../Lighting/EnvironmentQuery.hlsl"
#include "../Lighting/ScreenSpaceLighting.hlsl"
#include "MicrofacetShading.hlsl"
#include "ShadingLookup.hlsl"
#include "LightingResult.hlsl"
#if defined(_SUBSURFACE_PREINTEGRATED)
#include "DiffusionProfile.hlsl"
#endif

// The Surface shading model: a metallic-workflow GGX interface over a Lambert base, with optional optical features, each
// a material local keyword. A program includes exactly one shading model; its fixed function names bind the light loop,
// the environment and the pass functions at compile time (PrepareShading, ShadowNormal, EvaluateDirectLight,
// EvaluateEnvironmentDiffuse, EvaluateEnvironmentSpecular, ExportSurfaceProxy, SubsurfaceProfile).
//   _ANISOTROPY                Anisotropic GGX along the surface tangent; image lighting reads a bent normal.
//   _COATING                   A dielectric coat (F0 0.04) over the base; the base is attenuated by the coat's albedo.
//   _SHEEN                     A Charlie sheen lobe; the base is attenuated by the sheen's albedo.
//   _SUBSURFACE_SCREENSPACE    The diffusion profile is written for screen-space scattering of the diffuse.
//   _SUBSURFACE_PREINTEGRATED  The diffuse response of compact lights comes from the profile's pre-integrated table.
//   _TRANSMISSION              Thin diffuse transmission of light arriving on the back face.
//   _MULTILOBE                 A second GGX lobe at a scaled roughness, mixed with the first.
//   _IRIDESCENCE               A thin film over the base interface tints its reflectance.
// Energy: the base specular is compensated for multiple scattering, and every layer above the base removes its own
// directional albedo from the base, so no feature adds energy.

struct ShadingData
{
    SurfaceData surface;
    float3 N;
    float3 V;
    float NoV;
    MicrofacetData base;
    // GGX split-sum terms of the base lobe at (NoV, roughness), and its multiple-scattering compensation.
    float2 splitSum;
    float3 energyCompensation;
    // The share of light that reaches the base through the layers above it (coat, sheen).
    float3 baseTransmittance;
#if defined(_ANISOTROPY)
    float3 T;
    float3 B;
    float alphaT;
    float alphaB;
#endif
#if defined(_COATING)
    MicrofacetData coat;
    // Coat directional albedo times the coat mask.
    float coatAlbedo;
#endif
#if defined(_SHEEN)
    float sheenAlpha;
    float sheenAlbedo;
#endif
#if defined(_MULTILOBE)
    MicrofacetData secondLobe;
    float2 secondSplitSum;
    float3 secondEnergyCompensation;
#endif
#if defined(_SUBSURFACE_PREINTEGRATED)
    uint profileSlice;
    // Profile scatter distance times curvature, the pre-integrated table axis.
    float scaledCurvature;
#endif
};

ShadingData PrepareShading(SurfaceData surface, float3 V)
{
    ShadingData shading;
    shading.surface = surface;
    shading.N = surface.normalWS;
    shading.V = V;
    shading.NoV = max(saturate(dot(shading.N, V)), 1e-4);
    shading.base = PrepareMicrofacet(surface.baseColor, surface.metallic, surface.specularLevel, surface.roughness);
#if defined(_IRIDESCENCE)
    float3 filmFresnel0 = ThinFilmFresnel(1.0, shading.NoV, surface.iridescenceThickness, shading.base.fresnel0);
    shading.base.fresnel0 = lerp(shading.base.fresnel0, filmFresnel0, surface.iridescence);
#endif
    shading.splitSum = SampleShadingLookup(shading.NoV, shading.base.perceptualRoughness).rg;
    shading.energyCompensation = SpecularEnergyCompensation(shading.splitSum, shading.base.fresnel0);
    shading.baseTransmittance = 1;
#if defined(_ANISOTROPY)
    shading.T = normalize(surface.tangentWS - shading.N * dot(surface.tangentWS, shading.N) + 1e-6);
    shading.B = cross(shading.N, shading.T);
    AnisotropicAlpha(shading.base.alpha, surface.anisotropy, shading.alphaT, shading.alphaB);
#endif
#if defined(_COATING)
    shading.coat = PrepareDielectric(0.04, surface.coatRoughness);
    float2 coatSplitSum = SampleShadingLookup(shading.NoV, shading.coat.perceptualRoughness).rg;
    shading.coatAlbedo = surface.coatMask * SpecularAlbedo(coatSplitSum, 0.04, 1).x;
    shading.baseTransmittance *= 1 - shading.coatAlbedo;
#endif
#if defined(_SHEEN)
    float sheenRoughness = clamp(surface.sheenRoughness, 0.04, 1);
    shading.sheenAlpha = pow2(sheenRoughness);
    shading.sheenAlbedo = SampleShadingLookup(shading.NoV, sheenRoughness).b;
    shading.baseTransmittance *= 1 - max3(surface.sheenColor.r, surface.sheenColor.g, surface.sheenColor.b) * shading.sheenAlbedo;
#endif
#if defined(_MULTILOBE)
    shading.secondLobe = PrepareMicrofacet(surface.baseColor, surface.metallic, surface.specularLevel, surface.roughness * surface.secondLobeRoughnessScale);
    shading.secondLobe.fresnel0 = shading.base.fresnel0;
    shading.secondSplitSum = SampleShadingLookup(shading.NoV, shading.secondLobe.perceptualRoughness).rg;
    shading.secondEnergyCompensation = SpecularEnergyCompensation(shading.secondSplitSum, shading.base.fresnel0);
#endif
#if defined(_SUBSURFACE_PREINTEGRATED)
    // A profile outside the asset's list scatters nothing, as in screen-space scattering: zero curvature keeps the cosine.
    uint profileCount, profileStride;
    SRV_DiffusionProfiles.GetDimensions(profileCount, profileStride);
    uint profileSlot = max(surface.diffusionProfile, 1u) - 1u;
    shading.profileSlice = min(profileSlot, profileCount - 1u);
    shading.scaledCurvature = profileSlot < profileCount ? SRV_DiffusionProfiles[profileSlot].scatterAlbedoDistance.w * surface.curvature : 0;
#endif
    return shading;
}

// The normal that offsets a shadow lookup: a transmitting surface lit from behind offsets toward the light.
float3 ShadowNormal(ShadingData shading, float3 L)
{
#if defined(_TRANSMISSION)
    return dot(shading.N, L) < 0 ? -shading.N : shading.N;
#else
    return shading.N;
#endif
}

float3 SurfaceLobeSpecular(ShadingData shading, float3 L)
{
#if defined(_ANISOTROPY)
    float3 specular = EvaluateAnisotropicSpecular(shading.base, shading.N, shading.T, shading.B, shading.alphaT, shading.alphaB, shading.V, L);
#else
    float3 specular = EvaluateMicrofacetSpecular(shading.base, shading.N, shading.V, L);
#endif
    specular *= shading.energyCompensation;
#if defined(_MULTILOBE)
    float3 secondSpecular = EvaluateMicrofacetSpecular(shading.secondLobe, shading.N, shading.V, L) * shading.secondEnergyCompensation;
    specular = lerp(specular, secondSpecular, shading.surface.secondLobeMix);
#endif
    return specular;
}

LightingResult EvaluateDirectLight(ShadingData shading, LightSample light)
{
    LightingResult result = ZeroLightingResult();
    LightLobe lobe = SampleLightLobe(light, shading.N, shading.V, shading.base.perceptualRoughness);

    float3 diffuseIrradiance = lobe.diffuse;
#if defined(_SUBSURFACE_PREINTEGRATED)
    float centerIrradiance;
    if (LightCenterIrradiance(light, centerIrradiance))
    {
        diffuseIrradiance = PreIntegratedSkinResponse(shading.profileSlice, dot(shading.N, light.L), shading.scaledCurvature) * centerIrradiance;
    }
#endif
    result.diffuse = Diffuse_Lambert(shading.base.diffuseColor) * diffuseIrradiance * shading.baseTransmittance;
    result.specular = SurfaceLobeSpecular(shading, lobe.specularL) * lobe.specular * shading.baseTransmittance;

#if defined(_COATING)
    LightLobe coatLobe = SampleLightLobe(light, shading.N, shading.V, shading.coat.perceptualRoughness);
    result.specular += EvaluateMicrofacetSpecular(shading.coat, shading.N, shading.V, coatLobe.specularL) * coatLobe.specular * shading.surface.coatMask;
#endif
#if defined(_SHEEN)
    // A broad lobe: evaluated toward the emitter's center and scaled by the cosine receiver's irradiance.
    float sheenNoH = saturate(dot(shading.N, normalize(shading.V + light.L)));
    float sheenNoL = saturate(dot(shading.N, light.L));
    result.specular += shading.surface.sheenColor * D_Charlie(sheenNoH, shading.sheenAlpha) * Vis_Neubelt(sheenNoL, shading.NoV) * lobe.diffuse;
#endif
#if defined(_TRANSMISSION)
    result.transmission = ThinDiffuseTransmission(shading.surface.transmissionColor, SampleLightIrradiance(light, -shading.N)) * shading.baseTransmittance;
#endif
    return result;
}

// The base lobe's diffuse color after the layers above it, the color the geometry draw multiplies indirect irradiance by.
float3 GeometryDiffuseColor(ShadingData shading)
{
    return shading.base.diffuseColor * shading.baseTransmittance;
}

float3 EvaluateEnvironmentDiffuse(ShadingData shading, BakedLighting baked, ScreenSpaceLighting screenSpace)
{
    float3 diffuse = ComposeIndirectDiffuse(screenSpace, GeometryDiffuseColor(shading), EnvironmentIrradiance(baked, shading.N), shading.surface.occlusion);
#if defined(_TRANSMISSION)
    float3 backIrradiance = EnvironmentIrradiance(baked, -shading.N) * shading.surface.occlusion * screenSpace.occlusion;
    diffuse += shading.surface.transmissionColor * shading.baseTransmittance * backIrradiance;
#endif
    return diffuse;
}

// positionSS and viewDepth select the reflection probe cluster.
float3 EvaluateEnvironmentSpecular(ShadingData shading, float3 positionWS, uint2 positionSS, float viewDepth, ScreenSpaceLighting screenSpace)
{
    float3 reflectionNormal = shading.N;
#if defined(_ANISOTROPY)
    // Positive anisotropy stretches the highlight along T (AnisotropicAlpha), so the brush grain runs along B.
    float3 grain = shading.surface.anisotropy >= 0 ? shading.B : shading.T;
    reflectionNormal = AnisotropicReflectionNormal(grain, shading.N, shading.V, shading.surface.anisotropy, shading.base.perceptualRoughness);
#endif
    float3 R = reflect(-shading.V, reflectionNormal);
    float roughness = shading.base.perceptualRoughness;
    float3 baseAlbedo = SpecularAlbedo(shading.splitSum, shading.base.fresnel0, shading.base.fresnel90) * shading.energyCompensation;
    float3 specular = ComposeEnvironmentSpecular(screenSpace, EnvironmentSpecular(positionWS, R, roughness, positionSS, viewDepth), roughness, shading.NoV) * baseAlbedo;
#if defined(_MULTILOBE)
    float secondRoughness = shading.secondLobe.perceptualRoughness;
    float3 secondAlbedo = SpecularAlbedo(shading.secondSplitSum, shading.base.fresnel0, shading.base.fresnel90) * shading.secondEnergyCompensation;
    float3 secondSpecular = ComposeEnvironmentSpecular(screenSpace, EnvironmentSpecular(positionWS, R, secondRoughness, positionSS, viewDepth), secondRoughness, shading.NoV) * secondAlbedo;
    specular = lerp(specular, secondSpecular, shading.surface.secondLobeMix);
#endif
    specular *= shading.baseTransmittance;
#if defined(_COATING)
    float3 coatR = reflect(-shading.V, shading.N);
    float coatRoughness = shading.coat.perceptualRoughness;
    specular += ComposeEnvironmentSpecular(screenSpace, EnvironmentSpecular(positionWS, coatR, coatRoughness, positionSS, viewDepth), coatRoughness, shading.NoV) * shading.coatAlbedo;
#endif
#if defined(_SHEEN)
    float sheenRoughness = sqrt(shading.sheenAlpha);
    specular += ComposeEnvironmentSpecular(screenSpace, EnvironmentSpecular(positionWS, R, sheenRoughness, positionSS, viewDepth), sheenRoughness, shading.NoV)
        * shading.surface.sheenColor * shading.sheenAlbedo;
#endif
    return specular;
}

// The share of light a translucent surface lets through toward its refraction at normal viewing: one minus the base
// interface's directional albedo.
float3 SurfaceInterfaceTransmittance(ShadingData shading)
{
    return 1 - SpecularAlbedo(shading.splitSum, shading.base.fresnel0, shading.base.fresnel90);
}

// The Standard proxy of this surface for screen-space and reflection consumers: a coat raises the proxy's roughness
// toward the coat's by its mask; the normal stays the base's.
SurfaceProxy ExportSurfaceProxy(ShadingData shading)
{
    SurfaceProxy proxy;
    proxy.baseColor = shading.surface.baseColor;
    proxy.roughness = shading.surface.roughness;
    proxy.normalWS = shading.N;
    proxy.metallic = shading.surface.metallic;
    proxy.specularLevel = shading.surface.specularLevel;
#if defined(_COATING)
    proxy.roughness = lerp(proxy.roughness, shading.surface.coatRoughness, shading.surface.coatMask);
#endif
    return proxy;
}

// The profile screen-space scattering blurs this pixel's diffuse with (sideband 1..15), 0 for no scattering.
uint SubsurfaceProfile(ShadingData shading)
{
#if defined(_SUBSURFACE_SCREENSPACE)
    return shading.surface.diffusionProfile;
#else
    return 0u;
#endif
}

// A deferred pixel stores the Standard surface in the GBuffer; deferred shading rebuilds it here.
SurfaceData SurfaceFromProxy(SurfaceProxy proxy)
{
    SurfaceData surface = InitSurfaceData(proxy.normalWS);
    surface.baseColor = proxy.baseColor;
    surface.metallic = proxy.metallic;
    surface.roughness = proxy.roughness;
    surface.specularLevel = proxy.specularLevel;
    return surface;
}

#endif
