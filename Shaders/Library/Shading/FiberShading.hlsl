// Fiber shading model

#ifndef INFINITY_FIBER_SHADING_INCLUDED
#define INFINITY_FIBER_SHADING_INCLUDED
#if defined(INFINITY_SHADING_MODEL)
#error A program includes exactly one shading model.
#endif
#define INFINITY_SHADING_MODEL
// SurfaceData carries the fiber fields (fiberTangentWS, fiberShift, fiberScatter, fiberTransmission).
#define INFINITY_SHADING_FIBER

#include "../Common.hlsl"
#include "../BSDF/Fresnel.hlsl"
#include "../BSDF/Fiber.hlsl"
#include "../GBufferPack.hlsl"
#include "../Material/SurfaceData.hlsl"
#include "../Lighting/LightSample.hlsl"
#include "../Lighting/EnvironmentQuery.hlsl"
#include "../Lighting/ScreenSpaceLighting.hlsl"
#include "ShadingLookup.hlsl"
#include "LightingResult.hlsl"

// The Fiber shading model of hair strands: Marschner R, TT and TRT lobes with multiple scattering (BSDF/Fiber.hlsl). A
// strand has no surface normal; screen-space consumers and image lighting see the view-facing fiber normal.
// Limits: no deep opacity shadows, and image lighting approximates the strand by a GGX lobe and a scattering term.

struct ShadingData
{
    SurfaceData surface;
    float3 T;
    float3 V;
    // The view-facing fiber normal (FiberViewNormal).
    float3 N;
    float NoV;
    FiberParameters fiber;
    float2 splitSum;
};

ShadingData PrepareShading(SurfaceData surface, float3 V)
{
    ShadingData shading;
    shading.surface = surface;
    shading.T = normalize(surface.fiberTangentWS + 1e-6);
    shading.V = V;
    shading.N = FiberViewNormal(shading.T, V);
    shading.NoV = max(saturate(dot(shading.N, V)), 1e-4);
    shading.fiber.color = surface.baseColor;
    shading.fiber.roughness = surface.roughness;
    shading.fiber.specular = 2 * surface.specularLevel;
    shading.fiber.shift = surface.fiberShift;
    shading.fiber.scatter = surface.fiberScatter;
    shading.fiber.transmission = surface.fiberTransmission;
    shading.splitSum = SampleShadingLookup(shading.NoV, clamp(surface.roughness, 0.04, 1)).rg;
    return shading;
}

// A strand is lit from every side: its shadow lookup offsets toward the light.
float3 ShadowNormal(ShadingData shading, float3 L)
{
    return dot(shading.N, L) < 0 ? -shading.N : shading.N;
}

// The scattering function carries its own cosine, so it multiplies the irradiance on a receiver facing the emitter.
LightingResult EvaluateDirectLight(ShadingData shading, LightSample light)
{
    LightingResult result = ZeroLightingResult();
    float3 irradiance = SampleLightIrradiance(light, light.L);
    result.specular = EvaluateFiberScattering(shading.fiber, shading.T, shading.V, light.L) * irradiance;
    return result;
}

// Multiple scattering approximates the strand's diffuse response: tinted by the square root of the absorption color.
float3 GeometryDiffuseColor(ShadingData shading)
{
    return sqrt(max(shading.fiber.color, 0)) * shading.fiber.scatter;
}

float3 EvaluateEnvironmentDiffuse(ShadingData shading, BakedLighting baked, ScreenSpaceLighting screenSpace)
{
    return ComposeIndirectDiffuse(screenSpace, GeometryDiffuseColor(shading), EnvironmentIrradiance(baked, shading.N), shading.surface.occlusion);
}

// The primary reflection as a GGX lobe of the strand's roughness on the view-facing normal, with the cuticle's Fresnel.
float3 EvaluateEnvironmentSpecular(ShadingData shading, float3 positionWS, uint2 positionSS, float viewDepth, ScreenSpaceLighting screenSpace)
{
    float roughness = clamp(shading.surface.roughness, 0.04, 1);
    float3 R = reflect(-shading.V, shading.N);
    float fiberFresnel0 = IorToFresnel(FIBER_IOR, 1.0);
    float3 albedo = SpecularAlbedo(shading.splitSum, fiberFresnel0, 1) * shading.fiber.specular;
    return ComposeEnvironmentSpecular(screenSpace, EnvironmentSpecular(positionWS, R, roughness, positionSS, viewDepth), roughness, shading.NoV) * albedo;
}

SurfaceProxy ExportSurfaceProxy(ShadingData shading)
{
    SurfaceProxy proxy;
    proxy.baseColor = shading.surface.baseColor;
    proxy.roughness = shading.surface.roughness;
    proxy.normalWS = shading.N;
    proxy.metallic = 0;
    proxy.specularLevel = shading.surface.specularLevel;
    return proxy;
}

uint SubsurfaceProfile(ShadingData shading)
{
    return 0u;
}

#endif
