// Fresnel

#ifndef INFINITY_BSDF_FRESNEL_INCLUDED
#define INFINITY_BSDF_FRESNEL_INCLUDED

#include "../Common.hlsl"

// Reflectance at normal incidence of an interface between two indices of refraction.
float IorToFresnel(float transmittedIor, float incidentIor)
{
    return pow2(transmittedIor - incidentIor) / pow2(transmittedIor + incidentIor);
}

float3 IorToFresnel(float3 transmittedIor, float3 incidentIor)
{
    return pow2(transmittedIor - incidentIor) / pow2(transmittedIor + incidentIor);
}

// Index of refraction of a dielectric against air from its reflectance at normal incidence.
float FresnelToIor(float fresnel0)
{
    float root = sqrt(saturate(fresnel0));
    return (1 + root) / max(1 - root, 1e-4);
}

// Schlick's approximation between reflectance at normal (F0) and grazing (F90) incidence.
float F_Schlick(float F0, float F90, float cosTheta)
{
    return F0 + (F90 - F0) * pow5(1 - cosTheta);
}

float3 F_Schlick(float3 F0, float3 F90, float cosTheta)
{
    return F0 + (F90 - F0) * pow5(1 - cosTheta);
}

// Grazing reflectance that fades below 2% F0: no real material reflects that little, so it reads as cavity shadowing (Karis 2013).
float3 F90FromFresnel0(float3 fresnel0)
{
    return saturate(50 * fresnel0.g);
}

// Exact unpolarized dielectric Fresnel for the index implied by F0.
float3 F_Dielectric(float3 F0, float cosTheta)
{
    float3 root = sqrt(clamp(F0, 0, 0.99));
    float3 n = (1 + root) / (1 - root);
    float3 g = sqrt(n * n + cosTheta * cosTheta - 1);
    return 0.5 * pow2((g - cosTheta) / (g + cosTheta)) * (1 + pow2(((g + cosTheta) * cosTheta - 1) / ((g - cosTheta) * cosTheta + 1)));
}

#endif
