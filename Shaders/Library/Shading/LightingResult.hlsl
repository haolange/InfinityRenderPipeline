// Lighting result

#ifndef INFINITY_LIGHTING_RESULT_INCLUDED
#define INFINITY_LIGHTING_RESULT_INCLUDED

// What a shading model returns for one light per unit sample radiance, and what the light loop accumulates after
// multiplying by radiance and visibility. Diffuse is the share screen-space scattering may blur; transmission is light
// that crossed the surface from behind.
struct LightingResult
{
    float3 diffuse;
    float3 specular;
    float3 transmission;
};

LightingResult ZeroLightingResult()
{
    LightingResult result;
    result.diffuse = 0;
    result.specular = 0;
    result.transmission = 0;
    return result;
}

bool LightingResultIsZero(LightingResult result)
{
    return !any((result.diffuse + result.specular + result.transmission) > 0);
}

void AccumulateLighting(inout LightingResult total, LightingResult result, float3 scale)
{
    total.diffuse += result.diffuse * scale;
    total.specular += result.specular * scale;
    total.transmission += result.transmission * scale;
}

float3 LightingResultTotal(LightingResult result)
{
    return result.diffuse + result.specular + result.transmission;
}

#endif
