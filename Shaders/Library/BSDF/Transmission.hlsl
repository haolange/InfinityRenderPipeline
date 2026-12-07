// Transmission

#ifndef INFINITY_BSDF_TRANSMISSION_INCLUDED
#define INFINITY_BSDF_TRANSMISSION_INCLUDED

#include "../Common.hlsl"

// Diffuse transmission of a thin translucent sheet (leaf, ear, paper): light arriving on the back face leaves the front
// face as a Lambertian lobe tinted by the transmission color. backIrradiance is the light's irradiance on the back face.
float3 ThinDiffuseTransmission(float3 transmissionColor, float3 backIrradiance)
{
    return transmissionColor * Inv_Pi * backIrradiance;
}

// Beer-Lambert transmittance through a slab of the given thickness for a tint seen at unit thickness.
float3 SlabTransmittance(float3 tint, float thickness)
{
    return pow(max(tint, 1e-4), max(thickness, 0));
}

#endif
