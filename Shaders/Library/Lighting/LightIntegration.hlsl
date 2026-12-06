// Light integration

#ifndef INFINITY_LIGHT_INTEGRATION_INCLUDED
#define INFINITY_LIGHT_INTEGRATION_INCLUDED

#if !defined(INFINITY_SHADING_MODEL)
#error Include the program's shading model before LightIntegration.hlsl.
#endif

#include "../Lighting.hlsl"
#include "LightSample.hlsl"
#include "LightVisibility.hlsl"

// The direct-light loop every lit program runs: the directional lights, then the clustered local lights of the pixel's
// tile and depth bin, each filtered by the receiver's light channels. The loop builds the light sample, lets the
// shading model (EvaluateDirectLight) shape and weigh it, and asks for visibility only when the model returned light;
// it never names a material.

LightingResult EvaluateDirectLighting(ShadingData shading, LightVisibilityInputs visibility)
{
    LightingResult total = ZeroLightingResult();
    for (int i = 0; i < g_DirectionalLightCount; i++)
    {
        LightRecord light = g_LightRecordBuffer[i];
        if ((light.lightLayer & visibility.layer) == 0)
        {
            continue;
        }
        LightSample sample = BuildDirectionalLightSample(light, visibility.positionWS);
        if (!any(sample.radiance > 0))
        {
            continue;
        }
        LightingResult result = EvaluateDirectLight(shading, sample);
        if (LightingResultIsZero(result))
        {
            continue;
        }
        float shadow = DirectionalLightVisibility(light, visibility, ShadowNormal(shading, sample.L), i == g_SunRecordIndex);
        AccumulateLighting(total, result, sample.radiance * shadow);
    }

    LightLoopState lightLoop;
    BeginLightLoop(visibility.positionSS, visibility.viewDepth, lightLoop);
    uint recordIndex;
    [loop]
    while (NextLight(lightLoop, recordIndex))
    {
        LightRecord light = g_LightRecordBuffer[recordIndex];
        if ((light.lightLayer & visibility.layer) == 0)
        {
            continue;
        }
        float window = LocalLightWindow(light, visibility.positionWS);
        if (window <= 0)
        {
            continue;
        }
        LightSample sample = BuildLocalLightSample(light, visibility.positionWS, window);
        if (!any(sample.radiance > 0))
        {
            continue;
        }
        LightingResult result = EvaluateDirectLight(shading, sample);
        if (LightingResultIsZero(result))
        {
            continue;
        }
        float shadow = LocalLightVisibility(light, visibility, ShadowNormal(shading, sample.L));
        AccumulateLighting(total, result, sample.radiance * shadow);
    }
    return total;
}

#endif
