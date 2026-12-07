// Shading look-up tables

#ifndef INFINITY_SHADING_LOOKUP_INCLUDED
#define INFINITY_SHADING_LOOKUP_INCLUDED

#include "../Common.hlsl"

// Produced by ShadingLookupPass (Compute_ShadingLookup, owner ShadingLookupTables) and bound to every shading pass.
// SRV_ShadingLookup (R16G16B16A16_UNorm, SHADING_LOOKUP_SIZE^2, u = N.V, v = perceptual roughness):
//   r, g: GGX split-sum scale and bias of the shading models' visibility, so a lobe with reflectances F0 and F90
//         reflects F0 * r + F90 * g of uniform white light;
//   b:    Charlie sheen directional albedo.
// SRV_PreIntegratedSkin (R16G16B16A16_UNorm, PRE_INTEGRATED_SKIN_SIZE^2, slice i = diffusion profile i + 1,
//   u = N.L * 0.5 + 0.5, v = sqrt(scatter distance * curvature / PRE_INTEGRATED_SKIN_CURVATURE_RANGE)): the per-channel
//   diffuse response that replaces the clamped cosine, the Penner 2011 ring integral of the profile's Burley radial
//   distribution. The square root spends the texels on the gentle curvatures of real faces.
#define SHADING_LOOKUP_SIZE 128
#define PRE_INTEGRATED_SKIN_SIZE 128
#define PRE_INTEGRATED_SKIN_CURVATURE_RANGE 2.0

Texture2D<float4> SRV_ShadingLookup;
Texture2DArray<float4> SRV_PreIntegratedSkin;

float2 ShadingLookupUV(float2 coordinates, float size)
{
    return (saturate(coordinates) * (size - 1) + 0.5) / size;
}

// GGX split-sum terms (scale, bias) and the sheen directional albedo.
float3 SampleShadingLookup(float NoV, float perceptualRoughness)
{
    float2 uv = ShadingLookupUV(float2(NoV, perceptualRoughness), SHADING_LOOKUP_SIZE);
    return SRV_ShadingLookup.SampleLevel(Global_bilinear_clamp_sampler, uv, 0).rgb;
}

// Directional albedo of a GGX lobe with reflectances F0 and F90.
float3 SpecularAlbedo(float2 splitSum, float3 fresnel0, float3 fresnel90)
{
    return fresnel0 * splitSum.x + fresnel90 * splitSum.y;
}

// Multiple-scattering energy compensation of a GGX lobe (Kulla and Conty 2017, Fdez-Aguera 2019): single scattering
// keeps splitSum.x + splitSum.y of white light, the rest returns through further bounces tinted by F0.
float3 SpecularEnergyCompensation(float2 splitSum, float3 fresnel0)
{
    return 1 + fresnel0 * (rcp(max(splitSum.x + splitSum.y, 1e-4)) - 1);
}

// Table coordinate of a scatter distance times curvature, and its inverse for the generator.
float PreIntegratedSkinCoordinate(float scaledCurvature)
{
    return sqrt(saturate(scaledCurvature / PRE_INTEGRATED_SKIN_CURVATURE_RANGE));
}

float PreIntegratedSkinCurvature(float coordinate)
{
    return pow2(coordinate) * PRE_INTEGRATED_SKIN_CURVATURE_RANGE;
}

// Per-channel diffuse response of pre-integrated skin for a light at N.L on a surface whose curvature times the
// profile's scatter distance is scaledCurvature.
float3 PreIntegratedSkinResponse(uint profileSlice, float NoL, float scaledCurvature)
{
    float2 coordinates = float2(NoL * 0.5 + 0.5, PreIntegratedSkinCoordinate(scaledCurvature));
    float2 uv = ShadingLookupUV(coordinates, PRE_INTEGRATED_SKIN_SIZE);
    return SRV_PreIntegratedSkin.SampleLevel(Global_bilinear_clamp_sampler, float3(uv, profileSlice), 0).rgb;
}

#endif
