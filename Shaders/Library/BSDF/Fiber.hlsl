// Fiber

#ifndef INFINITY_BSDF_FIBER_INCLUDED
#define INFINITY_BSDF_FIBER_INCLUDED

#include "../Common.hlsl"

// Marschner hair scattering with the R, TT and TRT lobes in the real-time approximation of Karis 2016 ("Physically Based
// Hair Shading in Unreal"), plus its wrapped Kajiya-Kay term for multiple scattering. T is the fiber direction (root to
// tip), V and L point away from the surface.

#define FIBER_IOR 1.55

struct FiberParameters
{
    // Absorption color: the hair's base color in [0, 1].
    float3 color;
    // Longitudinal roughness of the R lobe; TT and TRT widen it.
    float roughness;
    // Scale of the primary reflection.
    float specular;
    // Cuticle tilt in radians (about 0.035); R shifts by -2 tilt, TT by +1 and TRT by +4.
    float shift;
    // Weight of the multiple-scattering approximation.
    float scatter;
    // Weight of the light transmitted through the fiber toward the viewer (TT).
    float transmission;
};

float FiberGaussian(float width, float theta)
{
    return exp(-0.5 * pow2(theta) / pow2(width)) / (sqrt(2 * Pi) * width);
}

float FiberFresnel(float cosTheta)
{
    float F0 = pow2((1 - FIBER_IOR) / (1 + FIBER_IOR));
    return F0 + (1 - F0) * pow5(1 - cosTheta);
}

float FiberArcSin(float x)
{
    return asinFast(clamp(x, -1, 1));
}

// Single and multiple scattering of one light; the caller multiplies by radiance and visibility. The result already
// contains the cosine.
float3 EvaluateFiberScattering(FiberParameters fiber, float3 T, float3 V, float3 L)
{
    float roughness = clamp(fiber.roughness, 1.0 / 255.0, 1);
    float VoL = dot(V, L);
    float sinThetaL = clamp(dot(T, L), -1, 1);
    float sinThetaV = clamp(dot(T, V), -1, 1);
    float cosThetaD = cos(0.5 * abs(FiberArcSin(sinThetaV) - FiberArcSin(sinThetaL)));
    cosThetaD = max(cosThetaD, 1e-3);

    float3 Lp = L - sinThetaL * T;
    float3 Vp = V - sinThetaV * T;
    float cosPhi = dot(Lp, Vp) * rsqrt(dot(Lp, Lp) * dot(Vp, Vp) + 1e-4);
    float cosHalfPhi = sqrt(saturate(0.5 + 0.5 * cosPhi));
    float etaPrime = 1.19 / cosThetaD + 0.36 * cosThetaD;

    float3 scattering = 0;

    // R: primary reflection on the cuticle.
    {
        float sinAlpha = sin(-2 * fiber.shift);
        float cosAlpha = cos(-2 * fiber.shift);
        float tiltShift = 2 * sinAlpha * (cosAlpha * cosHalfPhi * sqrt(saturate(1 - sinThetaV * sinThetaV)) + sinAlpha * sinThetaV);
        float longitudinal = FiberGaussian(roughness * sqrt(2.0) * cosHalfPhi, sinThetaL + sinThetaV - tiltShift);
        float azimuthal = 0.25 * cosHalfPhi;
        float fresnel = FiberFresnel(sqrt(saturate(0.5 + 0.5 * VoL)));
        scattering += fiber.specular * longitudinal * azimuthal * fresnel;
    }

    // TT: transmission through the fiber.
    {
        float longitudinal = FiberGaussian(roughness * 0.5, sinThetaL + sinThetaV - fiber.shift);
        float a = 1 / etaPrime;
        float h = cosHalfPhi * (1 + a * (0.6 - 0.8 * cosPhi));
        float fresnel = FiberFresnel(cosThetaD * sqrt(saturate(1 - h * h)));
        float transmittedFresnel = pow2(1 - fresnel);
        float3 absorption = pow(max(fiber.color, 1e-4), 0.5 * sqrt(saturate(1 - pow2(h * a))) / cosThetaD);
        float azimuthal = exp(-3.65 * cosPhi - 3.98);
        scattering += fiber.transmission * longitudinal * azimuthal * transmittedFresnel * absorption;
    }

    // TRT: internal reflection, the colored secondary highlight.
    {
        float longitudinal = FiberGaussian(roughness * 2, sinThetaL + sinThetaV - 4 * fiber.shift);
        float fresnel = FiberFresnel(cosThetaD * 0.5);
        float transmittedFresnel = pow2(1 - fresnel) * fresnel;
        float3 absorption = pow(max(fiber.color, 1e-4), 0.8 / cosThetaD);
        float azimuthal = exp(17 * cosPhi - 16.78);
        scattering += longitudinal * azimuthal * transmittedFresnel * absorption;
    }

    // Multiple scattering: wrapped Kajiya-Kay around the view-facing fiber normal, tinted by the absorption color.
    {
        float3 fiberNormal = normalize(V - T * sinThetaV + 1e-6);
        float wrapped = saturate((dot(fiberNormal, L) + 1) / 4);
        float kajiya = 1 - abs(sinThetaL);
        float diffuse = Inv_Pi * lerp(wrapped, kajiya, 0.33) * fiber.scatter;
        scattering += sqrt(max(fiber.color, 0)) * diffuse;
    }
    return max(scattering, 0);
}

// The view-facing normal of a fiber: the normal the screen-space effects and environment lighting see.
float3 FiberViewNormal(float3 T, float3 V)
{
    float3 projected = V - T * dot(T, V);
    float lengthSquared = dot(projected, projected);
    return lengthSquared > 1e-8 ? projected * rsqrt(lengthSquared) : V;
}

#endif
