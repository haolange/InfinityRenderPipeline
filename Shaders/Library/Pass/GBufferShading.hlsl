// GBuffer shading

#ifndef INFINITY_GBUFFER_SHADING_INCLUDED
#define INFINITY_GBUFFER_SHADING_INCLUDED

#include "../Sideband.hlsl"
#include "../Lighting/BakedLighting.hlsl"
#include "../Lighting/EnvironmentQuery.hlsl"

// RasterGBufferPass: what only the geometry draw knows, written once for both routes. GBuffer A/B take the surface proxy
// the shading model exports; Scene Color takes the indirect diffuse of the baked source or the sky, scaled by the
// material occlusion (deferred shading blends direct and environment light over it; forward shading replaces it). The
// sideband takes the mixed-light visibility, the light channels and the subsurface profile; R carries the source until forward shading.
struct GBufferFragmentOutput
{
    float4 gBufferA : SV_Target0;
    float4 gBufferB : SV_Target1;
    float3 sceneColor : SV_Target2;
#if defined(INFINITY_SIDEBAND)
    float4 sideband : SV_Target3;
#endif
};

GBufferFragmentOutput ShadeGBuffer(SurfaceGeometry geometry, SurfaceData surface)
{
    ShadingData shading = PrepareShading(surface, geometry.viewWS);

    GBufferFragmentOutput output;
    EncodeSurfaceProxy(ExportSurfaceProxy(shading), output.gBufferA, output.gBufferB);
    BakedLighting baked = FetchBakedLighting(geometry.lightmapUV, geometry.positionWS, surface.normalWS, geometry.viewWS, geometry.positionCS.xy, geometry.renderingLayer);
    output.sceneColor = GeometryDiffuseColor(shading) * EnvironmentIrradiance(baked, shading.N) * surface.occlusion;
#if defined(INFINITY_SIDEBAND)
    SidebandData sideband;
    sideband.DiffuseRatio = HasBakedLighting(baked) ? 1 : 0;
    sideband.BakedVisibility = SelectMixedLightVisibility(baked.shadowmask);
    sideband.LightChannels = geometry.renderingLayer & SIDEBAND_LIGHT_CHANNELS_ALL;
    sideband.Profile = SubsurfaceProfile(shading);
    output.sideband = PackSideband(sideband);
#endif
    return output;
}

#endif
