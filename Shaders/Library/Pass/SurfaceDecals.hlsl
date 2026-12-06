// Surface decals

#ifndef INFINITY_SURFACE_DECALS_INCLUDED
#define INFINITY_SURFACE_DECALS_INCLUDED

#include "../Material/SurfaceData.hlsl"
#include "../Geometry/SurfaceGeometry.hlsl"
#if defined(INFINITY_SHADING_RECEIVES_DECALS)
#include "../DBuffer.hlsl"
#include "../DecalCluster.hlsl"
#endif

// The decals of a model that receives them over the material surface: DBuffer first, clustered decals over it.
void ApplySurfaceDecals(SurfaceGeometry geometry, inout SurfaceData surface)
{
#if defined(INFINITY_SHADING_RECEIVES_DECALS)
#if defined(_DBUFFER)
    ApplyDBuffer(geometry.positionCS.xy * rcp(_ScreenParams.xy), surface);
#endif
#if defined(_CLUSTERED_DECALS)
    // The clustered decal maps sample with these derivatives inside the cluster loop, where control flow diverges.
    ApplyClusteredDecals(geometry.positionSS, geometry.viewDepth, geometry.positionWS, ddx(geometry.positionWS), ddy(geometry.positionWS),
        geometry.renderingLayer, surface);
#endif
#endif
}

#endif
