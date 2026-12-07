// Screen-space lighting

#ifndef INFINITY_SCREEN_SPACE_LIGHTING_INCLUDED
#define INFINITY_SCREEN_SPACE_LIGHTING_INCLUDED

#include "../Common.hlsl"
#include "../ScreenSpaceRadiance.hlsl"
#if defined(INFINITY_ANALYTIC_SHADOW)
#include "../AnalyticShadow.hlsl"
#endif

// The per-pixel indirect signals of the opaque depth, computed once for the pixel's surface proxy (GBuffer A/B): ambient
// and analytic occlusion, SSGI, SSR and the raster reflection volumes. Each pass sets every keyword it declares; a
// translucent pass declares none of them and its surfaces read the neutral values.

#if defined(INFINITY_AO)
Texture2D<float> SRV_OcclusionTexture;
#endif
#if defined(INFINITY_SSGI)
// Premultiplied indirect irradiance; SRV_SSGIConfidenceTexture is its confidence.
Texture2D<float4> SRV_SSGITexture;
Texture2D<float> SRV_SSGIConfidenceTexture;
#endif
#if defined(INFINITY_SSR)
// Premultiplied reflected radiance; SRV_SSRConfidence stores (shaded confidence, directional occlusion).
Texture2D<float4> SRV_SSRTexture;
Texture2D<float2> SRV_SSRConfidence;
#endif
#if defined(INFINITY_RASTER_REFLECTION)
// Premultiplied raster reflection volume radiance, coverage in alpha.
Texture2D<float4> SRV_RasterReflection;
#endif

struct ScreenSpaceLighting
{
    // Screen-space ambient occlusion times analytic indirect occlusion; it scales indirect diffuse and, through specular
    // occlusion, environment specular, never emission or direct light.
    float occlusion;
    // SSGI premultiplied irradiance in rgb, confidence in a.
    float4 indirectDiffuse;
    // SSR premultiplied radiance and (shaded confidence, directional occlusion).
    float3 reflection;
    float2 reflectionConfidence;
    // Raster reflection radiance, coverage in a.
    float4 rasterReflection;
};

ScreenSpaceLighting NeutralScreenSpaceLighting()
{
    ScreenSpaceLighting screenSpace;
    screenSpace.occlusion = 1;
    screenSpace.indirectDiffuse = 0;
    screenSpace.reflection = 0;
    screenSpace.reflectionConfidence = 0;
    screenSpace.rasterReflection = 0;
    return screenSpace;
}

// normalWS feeds the analytic indirect occlusion; layer is the receiver's light channels.
ScreenSpaceLighting LoadScreenSpaceLighting(uint2 positionSS, float viewDepth, float3 positionWS, float3 normalWS, uint layer)
{
    ScreenSpaceLighting screenSpace = NeutralScreenSpaceLighting();
#if defined(INFINITY_AO)
    screenSpace.occlusion = SRV_OcclusionTexture.Load(int3(positionSS, 0));
#endif
#if defined(INFINITY_ANALYTIC_SHADOW)
    screenSpace.occlusion *= EvaluateAnalyticIndirectOcclusion(positionSS, viewDepth, positionWS, normalWS, layer);
#endif
#if defined(INFINITY_SSGI)
    screenSpace.indirectDiffuse = float4(SRV_SSGITexture.Load(int3(positionSS, 0)).rgb, SRV_SSGIConfidenceTexture.Load(int3(positionSS, 0)));
#endif
#if defined(INFINITY_SSR)
    LoadScreenSpaceReflection(SRV_SSRTexture, SRV_SSRConfidence, positionSS, 0, screenSpace.reflection, screenSpace.reflectionConfidence);
#endif
#if defined(INFINITY_RASTER_REFLECTION)
    screenSpace.rasterReflection = SRV_RasterReflection.Load(int3(positionSS, 0));
#endif
    return screenSpace;
}

// Lagarde and de Rousiers 2014 roughness-aware specular occlusion from diffuse occlusion and view angle.
float SpecularOcclusion(float diffuseOcclusion, float perceptualRoughness, float NoV)
{
    float ao = saturate(diffuseOcclusion);
    return saturate(pow(max(saturate(NoV) + ao, 1e-4), exp2(-16.0 * saturate(perceptualRoughness) - 1.0)) - 1.0 + ao);
}

// Indirect diffuse of a lobe with diffuse color diffuseColor: the irradiance occluded by the material and the screen,
// then replaced by SSGI by its confidence. SSGI radiance is already lit and occluded, so only the color scales it.
float3 ComposeIndirectDiffuse(ScreenSpaceLighting screenSpace, float3 diffuseColor, float3 irradiance, float materialOcclusion)
{
    float3 indirect = diffuseColor * irradiance * materialOcclusion * screenSpace.occlusion;
    return indirect * (1 - saturate(screenSpace.indirectDiffuse.a)) + diffuseColor * screenSpace.indirectDiffuse.rgb;
}

// The radiance one specular lobe reflects before its directional albedo: the raster reflection over the probe and sky
// environment, occluded for the lobe's roughness, then replaced by SSR by its directional occlusion. Every specular lobe
// of a pixel reads the same screen-space signals, each with its own environment and albedo.
float3 ComposeEnvironmentSpecular(ScreenSpaceLighting screenSpace, float3 environment, float perceptualRoughness, float NoV)
{
    float3 radiance = screenSpace.rasterReflection.rgb + environment * (1 - saturate(screenSpace.rasterReflection.a));
    radiance *= SpecularOcclusion(screenSpace.occlusion, perceptualRoughness, NoV);
    float reflectionWeight = saturate(max(screenSpace.reflectionConfidence.x, screenSpace.reflectionConfidence.y));
    return radiance * (1 - reflectionWeight) + screenSpace.reflection;
}

#endif
