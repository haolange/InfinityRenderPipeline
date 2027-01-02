// Translucent shading

#ifndef INFINITY_TRANSLUCENT_SHADING_INCLUDED
#define INFINITY_TRANSLUCENT_SHADING_INCLUDED

#include "../TranslucentCommon.hlsl"
#include "../TranslucentOutput.hlsl"
#include "../Sideband.hlsl"
#include "../Lighting/BakedLighting.hlsl"
#include "../Lighting/ScreenSpaceLighting.hlsl"
#include "../Lighting/LightIntegration.hlsl"

// The lit translucent stages T0, T1 and T2: the same shading model as forward opaque, without the opaque depth's
// screen-space signals, written premultiplied (Blend One OneMinusSrcAlpha). Coverage is how much of the pixel the
// surface covers; transmittance is how much of the covered diffuse is replaced by the scene seen through it:
//   rgb = coverage * (specular + emission + (1 - T) * diffuse + T * interface * refracted * baseColor)
//   a   = coverage
// T1 samples the refracted scene from the color pyramid (_REFRACTION_PYRAMID). T0 and T2 have no pyramid: the scene
// behind shows through the blend untinted, a = coverage * (1 - T * interface). T0 also applies volumetric fog and aerial
// perspective in front of the surface (ApplyT0Fog).
#include "../TranslucentCoordinates.hlsl"
struct TranslucentFragmentOutput
{
    float4 color : SV_Target0;
#if defined(INFINITY_WRITE_REACTIVE_MASK)
    float reactive : SV_Target1;
#endif
    float2 motion : INFINITY_MOTION_TARGET;
};

// currentPositionCS and previousPositionCS are the unjittered clip positions of the motion target.
TranslucentFragmentOutput ShadeTranslucent(SurfaceGeometry geometry, SurfaceData surface, float4 currentPositionCS, float4 previousPositionCS)
{
    geometry.positionCS.xy = TranslucentScreenPosition(geometry.positionCS.xy);
    geometry.positionSS = min((uint2)geometry.positionCS.xy, (uint2)_ScreenParams.xy - 1);
    ShadingData shading = PrepareShading(surface, geometry.viewWS);

    BakedLighting baked = FetchBakedLighting(geometry.lightmapUV, geometry.positionWS, surface.normalWS, geometry.viewWS, geometry.positionCS.xy, geometry.renderingLayer);
    ScreenSpaceLighting screenSpace = NeutralScreenSpaceLighting();
    float3 receiverNormalWS = FacetNormalWS(ddx(geometry.positionWS), ddy(geometry.positionWS), geometry.normalWS);
    LightVisibilityInputs visibility = PrepareLightVisibility(geometry.positionWS, receiverNormalWS, geometry.viewDepth,
        SelectMixedLightVisibility(baked.shadowmask), geometry.positionSS, geometry.renderingLayer, false);
    LightingResult direct = EvaluateDirectLighting(shading, visibility);
    float3 diffuse = EvaluateEnvironmentDiffuse(shading, baked, screenSpace) + direct.diffuse + direct.transmission;
    ReflectionReceiver receiver = CreateBakedReflectionReceiver(baked, receiverNormalWS, surface.normalWS, geometry.viewWS);
    float3 specular = EvaluateEnvironmentSpecular(shading, receiver, geometry.positionSS, geometry.viewDepth, screenSpace) + direct.specular;

    float coverage = saturate(surface.coverage);
    float transmittance = saturate(surface.transmittance);
    float3 interfaceTransmittance = SurfaceInterfaceTransmittance(shading);
    float3 color = specular + surface.emission + (1 - transmittance) * diffuse;
    float alpha = coverage;
    float2 screenUV = geometry.positionCS.xy / _ScreenParams.xy;
#if defined(_REFRACTION_PYRAMID)
    float backDepth = InfinitySampleLevel(_TranslucentDepthTexture, Global_point_clamp_sampler, screenUV, 0).r;
    float thickness = saturate(abs(LinearEyeDepth(geometry.positionCS.z, _ZBufferParams) - LinearEyeDepth(backDepth, _ZBufferParams)) * 0.05);
    float3 refracted = SampleRefractionPyramid(screenUV, shading.N, _RefractionStrength * (0.25 + thickness), surface.roughness).rgb;
    color += transmittance * interfaceTransmittance * refracted * surface.baseColor;
#else
    alpha = coverage * (1 - transmittance * Luminance(interfaceTransmittance));
#endif
    float3 premultiplied = coverage * color;
#if defined(_VOLUMETRIC_FOG) || defined(_AERIAL_PERSPECTIVE)
#if defined(INFINITY_TRANSLUCENT_ADDITIVE)
    // An additive blend (a Shader Graph option) removes nothing behind, so the in-scatter in front is already there.
    float scatterWeight = 0;
#else
    float scatterWeight = alpha;
#endif
    premultiplied = ApplyT0Fog(premultiplied, scatterWeight, screenUV, length(geometry.positionWS - ViewPositionWS()));
#endif

    TranslucentFragmentOutput output;
    output.color = float4(premultiplied, alpha);
#if defined(INFINITY_WRITE_REACTIVE_MASK)
    output.reactive = TranslucentReactive(alpha);
#endif
    output.motion = SurfaceVelocity(currentPositionCS, previousPositionCS);
    return output;
}

#endif
