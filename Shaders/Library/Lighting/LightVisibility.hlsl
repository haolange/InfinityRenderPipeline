// Light visibility

#ifndef INFINITY_LIGHT_VISIBILITY_INCLUDED
#define INFINITY_LIGHT_VISIBILITY_INCLUDED

#include "LightRecord.hlsl"
#include "../ShadowSampling.hlsl"
#if defined(INFINITY_ANALYTIC_SHADOW)
#include "../AnalyticShadow.hlsl"
#endif

// What occludes a light at one point: the realtime shadow map mixed with the baked visibility, the screen-space contact
// shadow (ContactShadowPass) and the analytic capsule shadows. The light loop asks for it only when the shading model
// returned light to occlude.

Texture2D<float> SRV_CascadeShadowMap;
#if defined(INFINITY_LOCAL_SHADOW_MAP)
Texture2D<float> SRV_LocalShadowMap;
#endif
// Bound only in the variants that read them, so Metal never validates an unbound integer texture on the off path.
#if defined(INFINITY_CONTACT_SUN)
Texture2D<float> SRV_ContactShadowSun;
#endif
#if defined(INFINITY_CONTACT_MASK)
Texture2D<uint> SRV_ContactShadowMask;
#endif

// The per-pixel inputs of every light's visibility.
struct LightVisibilityInputs
{
    float3 positionWS;
    // The geometric receiver plane (FacetNormalWS), not the normal-mapped shading normal: shadow filters compare their
    // taps across it.
    float3 receiverNormalWS;
    float viewDepth;
    float2 bakedVisibility;
    uint2 positionSS;
    uint layer;
    float contactSun;
    uint contactMask;
};

// Screen-space contact results exist only for pixels of the opaque depth: a translucent surface passes false.
LightVisibilityInputs PrepareLightVisibility(float3 positionWS, float3 receiverNormalWS, float viewDepth, float2 bakedVisibility, uint2 positionSS, uint layer,
    bool screenSpaceContact)
{
    LightVisibilityInputs inputs;
    inputs.positionWS = positionWS;
    inputs.receiverNormalWS = receiverNormalWS;
    inputs.viewDepth = viewDepth;
    inputs.bakedVisibility = bakedVisibility;
    inputs.positionSS = positionSS;
    inputs.layer = layer;
    inputs.contactSun = 1;
    inputs.contactMask = 0;
#if defined(INFINITY_CONTACT_SUN)
    if (screenSpaceContact)
    {
        inputs.contactSun = SRV_ContactShadowSun.Load(int3(positionSS, 0));
    }
#endif
#if defined(INFINITY_CONTACT_MASK)
    if (screenSpaceContact)
    {
        inputs.contactMask = SRV_ContactShadowMask.Load(int3(positionSS, 0));
    }
#endif
    return inputs;
}

// isSun selects the contact sun result.
float DirectionalLightVisibility(LightRecord light, LightVisibilityInputs inputs, bool isSun)
{
    bool realtimeShadow = _CascadeCount > 0 && (light.flags & LIGHT_FLAG_SHADOW) != 0 && light.shadowSliceCount > 0;
    float shadow = realtimeShadow ? SampleCascadeShadow(SRV_CascadeShadowMap, light, inputs.positionWS, inputs.viewDepth, inputs.receiverNormalWS) : 1.0;
    shadow = MixBakedAndRealtimeShadow(light, shadow, inputs.bakedVisibility, inputs.viewDepth);
    if (isSun && (light.flags & LIGHT_FLAG_CONTACT) != 0)
    {
        shadow *= inputs.contactSun;
    }
#if defined(INFINITY_ANALYTIC_SHADOW)
    shadow *= EvaluateAnalyticDirectShadow(inputs.positionSS, inputs.viewDepth, inputs.positionWS, DirectionalLightL(light), 1e4, light.shape.w, inputs.layer);
#endif
    return shadow;
}

float LocalLightVisibility(LightRecord light, LightVisibilityInputs inputs)
{
#if defined(INFINITY_LOCAL_SHADOW_MAP)
    float shadow = MixBakedAndRealtimeShadow(light, SampleLocalShadow(SRV_LocalShadowMap, light, inputs.positionWS, inputs.receiverNormalWS), inputs.bakedVisibility, inputs.viewDepth);
#else
    float shadow = MixBakedAndRealtimeShadow(light, 1, inputs.bakedVisibility, inputs.viewDepth);
#endif
    shadow *= ContactShadowFromMask(light, inputs.contactMask);
#if defined(INFINITY_ANALYTIC_SHADOW)
    float3 toLight = light.positionRange.xyz - inputs.positionWS;
    float lightDistance = max(length(toLight), 1e-4);
    shadow *= EvaluateAnalyticDirectShadow(inputs.positionSS, inputs.viewDepth, inputs.positionWS, toLight / lightDistance, lightDistance,
        saturate(light.shape.x / lightDistance), inputs.layer);
#endif
    return shadow;
}

#endif
