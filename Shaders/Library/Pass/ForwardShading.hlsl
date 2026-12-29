// Forward shading

#ifndef INFINITY_FORWARD_SHADING_INCLUDED
#define INFINITY_FORWARD_SHADING_INCLUDED

#include "../Sideband.hlsl"
#include "../Lighting/BakedLighting.hlsl"
#include "../Lighting/ScreenSpaceLighting.hlsl"
#include "../Lighting/LightIntegration.hlsl"

// RasterForwardPass: the complete shading of a forward pixel in one execution, written to Scene Color with blending off.
// With a sideband it also writes the diffuse share; the pass masks that target to R, so G, B and A keep what the
// geometry draw wrote.
struct ForwardFragmentOutput
{
    float4 sceneColor : SV_Target0;
#if defined(INFINITY_SIDEBAND)
    float4 sideband : SV_Target1;
#endif
};

ForwardFragmentOutput ShadeForward(SurfaceGeometry geometry, SurfaceData surface)
{
    ShadingData shading = PrepareShading(surface, geometry.viewWS);

    BakedLighting baked = FetchBakedLighting(geometry.lightmapUV, geometry.positionWS, surface.normalWS, geometry.viewWS, geometry.positionCS.xy, geometry.renderingLayer);
    ScreenSpaceLighting screenSpace = LoadScreenSpaceLighting(geometry.positionSS, geometry.viewDepth, geometry.positionWS, shading.N, geometry.renderingLayer);
    float3 receiverNormalWS = FacetNormalWS(ddx(geometry.positionWS), ddy(geometry.positionWS), geometry.normalWS);
    LightVisibilityInputs visibility = PrepareLightVisibility(geometry.positionWS, receiverNormalWS, geometry.viewDepth,
        SelectMixedLightVisibility(baked.shadowmask), geometry.positionSS, geometry.renderingLayer, true);
    LightingResult direct = EvaluateDirectLighting(shading, visibility);
    float3 indirectDiffuse = EvaluateEnvironmentDiffuse(shading, baked, screenSpace);
    ReflectionReceiver receiver = CreateBakedReflectionReceiver(baked, receiverNormalWS, surface.normalWS, geometry.viewWS);
    float3 specular = EvaluateEnvironmentSpecular(shading, receiver, geometry.positionSS, geometry.viewDepth, screenSpace);
    float3 color = max(surface.emission + indirectDiffuse + LightingResultTotal(direct) + specular, 0);

    ForwardFragmentOutput output;
    output.sceneColor = float4(color, 1);
#if defined(INFINITY_SIDEBAND)
    output.sideband = float4(DiffuseRatio(indirectDiffuse + direct.diffuse, color), 0, 0, 0);
#endif
    return output;
}

#endif
