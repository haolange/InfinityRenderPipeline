// Surface geometry

#ifndef INFINITY_SURFACE_GEOMETRY_INCLUDED
#define INFINITY_SURFACE_GEOMETRY_INCLUDED

// What a geometry component hands the surface component at one fragment. A field the composed pass did not require
// (INFINITY_VARYING_*) holds a neutral value; the composition compiler requests exactly what the active stages read.
struct SurfaceGeometry
{
    float4 positionCS;
    uint2 positionSS;
    float3 positionWS;
    float3 viewWS;
    float viewDepth;
    // Interpolated vertex normal (flipped on back faces of two-sided surfaces) and the tangent frame around it.
    float3 normalWS;
    float3 tangentWS;
    float3 bitangentWS;
    float2 uv0;
    float2 uv1;
    float2 uv2;
    float2 uv3;
    float4 color;
    // uv1 with the renderer's lightmap scale and offset; zero for procedural instances, which have no lightmap.
    float2 lightmapUV;
    bool frontFace;
    uint renderingLayer;
};

// A tangent-space normal on the geometry's frame.
float3 TangentToWorldNormal(SurfaceGeometry geometry, float3 normalTS)
{
    return normalize(normalTS.x * geometry.tangentWS + normalTS.y * geometry.bitangentWS + normalTS.z * geometry.normalWS);
}

#endif
