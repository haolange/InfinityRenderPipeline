// Diffusion profile

#ifndef INFINITY_DIFFUSION_PROFILE_INCLUDED
#define INFINITY_DIFFUSION_PROFILE_INCLUDED

#include "../Common.hlsl"

// The pipeline asset's diffusion profiles, uploaded by ShadingLookupTables whenever one exists and read by the
// pre-integrated skin table, pre-integrated skin shading and screen-space scattering. Slot i holds profile i + 1.

// C# DiffusionProfileRecord (Runtime/Lighting/DiffusionProfile.cs, GPU-RECORD marker).
struct DiffusionProfileRecord
{
    // rgb: scatter albedo, w: scatter distance in world units.
    float4 scatterAlbedoDistance;
    // x: maximum radius in scatter distances, y: thickness (the share of the diffuse that scatters), zw: unused.
    float4 parameters;
};

StructuredBuffer<DiffusionProfileRecord> SRV_DiffusionProfiles;

// Per-channel Burley shape distance of a profile: the scatter distance tinted by the scatter albedo.
float3 DiffusionShapeDistance(DiffusionProfileRecord profile)
{
    return profile.scatterAlbedoDistance.w * profile.scatterAlbedoDistance.rgb;
}

// Burley normalized diffusion R(r) = s / (8π r) · (exp(−s r) + exp(−s r / 3)), s = 1 / scatter distance.
float3 EvaluateBurleyDiffusionProfile(float r, float3 scatteringDistance)
{
    float3 s = 1.0 / max(scatteringDistance, 0.0001);
    return s * (exp(-s * r) + exp(-s * r / 3.0)) / (8.0 * Pi * max(r, 0.0001));
}

#endif
