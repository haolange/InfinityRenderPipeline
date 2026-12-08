// Light sample

#ifndef INFINITY_LIGHT_SAMPLE_INCLUDED
#define INFINITY_LIGHT_SAMPLE_INCLUDED

#include "LightRecord.hlsl"
#include "LightShapes.hlsl"
#include "LightCookie.hlsl"

// One light as a shading model sees it at one point, before the receiver's orientation is known. The light loop builds
// it; a shading model asks it for the lobes it evaluates (SampleLightLobe, SampleLightIrradiance, LightCenterIrradiance),
// so a model with two specular lobes or a back face shapes the emitter for each of them.
struct LightSample
{
    LightRecord light;
    float3 positionWS;
    // Realtime radiance reaching the point: record radiance, local window and position cookie (cookie and IES).
    float3 radiance;
    // Unit direction from the point to the emitter's center.
    float3 L;
};

LightSample BuildDirectionalLightSample(LightRecord light, float3 positionWS)
{
    LightSample sample;
    sample.light = light;
    sample.positionWS = positionWS;
    sample.L = DirectionalLightL(light);
    sample.radiance = LightRadiance(light) * LightCookieColor(light, positionWS);
    return sample;
}

// window is LocalLightWindow(light, positionWS), which the loop tests before it builds the sample.
LightSample BuildLocalLightSample(LightRecord light, float3 positionWS, float window)
{
    LightSample sample;
    sample.light = light;
    sample.positionWS = positionWS;
    sample.L = LightHasFlag(light, LIGHT_FLAG_SPOT_BOX) ? -light.forward.xyz : normalize(light.positionRange.xyz - positionWS + 1e-6);
    sample.radiance = LightRadiance(light) * window * LightCookieColor(light, positionWS);
    return sample;
}

// The emitter shaped for one receiver normal and one GGX lobe, per unit sample radiance.
struct LightLobe
{
    // Irradiance of a cosine receiver with normal N: the shape's form factor, the light's diffuse weight and the emitter
    // texture's average.
    float3 diffuse;
    // Representative direction of the specular lobe, and its scale: N.L along it, falloff, energy widening, the light's
    // specular weight and the emitter texture at the lobe's roughness.
    float3 specularL;
    float3 specular;
};

LightLobe SampleLightLobe(LightSample sample, float3 N, float3 V, float perceptualRoughness)
{
    LightLobe lobe;
    if (IsDirectionalLight(sample.light))
    {
        float energy;
        lobe.specularL = SunDiskSpecularL(sample.light, reflect(-V, N), perceptualRoughness, energy);
        lobe.diffuse = saturate(dot(N, sample.L)) * LightDiffuseWeight(sample.light);
        lobe.specular = saturate(dot(N, lobe.specularL)) * energy * LightSpecularWeight(sample.light);
    }
    else
    {
        LightSourceShapeSample shape = EvaluateLocalLightSourceShape(sample.light, sample.positionWS, N, V, perceptualRoughness);
        lobe.specularL = shape.specularL;
        lobe.diffuse = shape.diffuseIrradiance * LightDiffuseWeight(sample.light);
        lobe.specular = shape.specularNoL * shape.specularFalloff * shape.specularEnergy * LightSpecularWeight(sample.light);
        if (LightHasCookie(sample.light))
        {
            float3 planarDiffuse, planarSpecular;
            LightPlanarCookie(sample.light, shape.emitterUV, perceptualRoughness, planarDiffuse, planarSpecular);
            lobe.diffuse *= planarDiffuse;
            lobe.specular *= planarSpecular;
        }
    }
    return lobe;
}

// Irradiance of a cosine receiver with normal N alone (a back face, a wrapped or transmitted lobe). The specular shaping
// of EvaluateLocalLightSourceShape is dead code here and compiles out.
float3 SampleLightIrradiance(LightSample sample, float3 N)
{
    if (IsDirectionalLight(sample.light))
    {
        return saturate(dot(N, sample.L)) * LightDiffuseWeight(sample.light);
    }
    LightSourceShapeSample shape = EvaluateLocalLightSourceShape(sample.light, sample.positionWS, N, N, 1);
    float3 irradiance = shape.diffuseIrradiance * LightDiffuseWeight(sample.light);
    if (LightHasCookie(sample.light))
    {
        float3 planarDiffuse, planarSpecular;
        LightPlanarCookie(sample.light, shape.emitterUV, 1, planarDiffuse, planarSpecular);
        irradiance *= planarDiffuse;
    }
    return irradiance;
}

// Irradiance at normal incidence toward L of a compact emitter (directional, collimated box, punctual, sphere): the
// factor a model multiplies by its own response to N.L. Extended emitters (rect, disk, line, tube) have no single
// direction and return false; such a model falls back to SampleLightLobe's form factor.
bool LightCenterIrradiance(LightSample sample, out float irradiance)
{
    LightRecord light = sample.light;
    irradiance = LightDiffuseWeight(light);
    if (IsDirectionalLight(light) || LightHasFlag(light, LIGHT_FLAG_SPOT_BOX))
    {
        return true;
    }
    if (IsPlanarLight(light) || light.shape.z > 0)
    {
        irradiance = 0;
        return false;
    }
    float3 center = light.positionRange.xyz - sample.positionWS;
    irradiance /= max(dot(center, center), max(light.shape.x * light.shape.x, 1e-8));
    return true;
}

#endif
