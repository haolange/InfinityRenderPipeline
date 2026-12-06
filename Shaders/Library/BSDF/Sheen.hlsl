// Sheen

#ifndef INFINITY_BSDF_SHEEN_INCLUDED
#define INFINITY_BSDF_SHEEN_INCLUDED

#include "../Common.hlsl"

// Charlie distribution of fiber-like surface scattering (Estevez and Kulla 2017); alpha is the squared sheen roughness.
float D_Charlie_NoPi(float NoH, float alpha)
{
    float invAlpha = rcp(max(alpha, 1e-4));
    float sin2h = max(1 - pow2(NoH), 0.0078125);
    return (2 + invAlpha) * pow(sin2h, invAlpha * 0.5) / 2;
}

float D_Charlie(float NoH, float alpha)
{
    return Inv_Pi * D_Charlie_NoPi(NoH, alpha);
}

// Neubelt and Pettineo 2013 visibility, the cheap smooth companion of the Charlie distribution.
float Vis_Neubelt(float NoL, float NoV)
{
    return rcp(4 * (NoL + NoV - NoL * NoV) + 1e-5);
}

// Fitted Charlie Smith shadowing term L(x) of Estevez and Kulla 2017.
float CharlieLambda(float x, float alpha)
{
    float r = saturate(alpha);
    r = 1 - (1 - r) * (1 - r);
    float a = lerp(25.3245, 21.5473, r);
    float b = lerp(3.32435, 3.82987, r);
    float c = lerp(0.16801, 0.19823, r);
    float d = lerp(-1.27393, -1.97760, r);
    float e = lerp(-4.85967, -4.32054, r);
    return a / (1 + b * pow(max(x, 1e-6), c)) + d * x + e;
}

// Physically based Charlie visibility (Estevez and Kulla 2017); the sheen lobe and its look-up table use Vis_Neubelt.
float Vis_Charlie(float NoL, float NoV, float alpha)
{
    float lambdaV = NoV < 0.5 ? exp(CharlieLambda(NoV, alpha)) : exp(2 * CharlieLambda(0.5, alpha) - CharlieLambda(1 - NoV, alpha));
    float lambdaL = NoL < 0.5 ? exp(CharlieLambda(NoL, alpha)) : exp(2 * CharlieLambda(0.5, alpha) - CharlieLambda(1 - NoL, alpha));
    return rcp((1 + lambdaV + lambdaL) * (4 * NoV * NoL) + 1e-5);
}

// Ashikhmin velvet distribution, an alternative fabric lobe.
float D_Ashikhmin_NoPi(float NoH, float alpha)
{
    float alpha2 = pow2(alpha);
    float d = (NoH - alpha2 * NoH) * NoH + alpha2;
    return rcp(1 + 4 * alpha2) * (1 + 4 * alpha2 * alpha2 / (d * d));
}

float D_Ashikhmin(float NoH, float alpha)
{
    return Inv_Pi * D_Ashikhmin_NoPi(NoH, alpha);
}

#endif
