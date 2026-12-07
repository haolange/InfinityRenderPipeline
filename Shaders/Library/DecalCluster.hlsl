#ifndef INFINITY_DECAL_CLUSTER
#define INFINITY_DECAL_CLUSTER
// Spatially indexed decal records in drawOrder priority inside each 3D frustum cluster.

#include "Common.hlsl"
#include "Spatial/SpatialClusterList.hlsl"
#include "Material/SurfaceData.hlsl"
#include "Material/DecalLook.hlsl"

// C# DecalRecord (Runtime/Decal/DecalContext.cs, GPU-RECORD marker).
struct DecalRecord
{
    // World to decal box (object space -0.5..0.5, projecting along -Y). The normalized xyz of the rows are the projector's
    // right, up and forward axes.
    float4 worldToBox0;
    float4 worldToBox1;
    float4 worldToBox2;
    // Linear base color; a = opacity.
    float4 baseColor;
    // x = roughness, y = metallic, z = specular level, w = normal scale.
    float4 materialParams;
    // fade = saturate(cos(angle) * x + y) on the surface normal against the projector's up axis; z = 1 when enabled.
    float4 angleFade;
    // xy = uv scale, zw = uv bias of the projected uv (object xz + 0.5).
    float4 uvScaleBias;
    // Slices of the base color, normal and mask maps in their texture arrays (DecalTextureArray); negative without a map.
    float4 mapSlices;
    // x = rendering layer mask, y = affect mask (DECAL_AFFECT_*).
    float4 layerAndAffect;
};

// C# DecalUniform (Runtime/Decal/DecalContext.cs, GPU-RECORD marker).
#if defined(_CLUSTERED_DECALS)
cbuffer DecalUniform
{
    float4 g_DecalClusterParams;
    float4 g_DecalZSliceParams;
    int g_DecalCount;
    int g_DecalPadding0;
    int g_DecalPadding1;
    int g_DecalPadding2;
};

StructuredBuffer<DecalRecord> SRV_DecalRecords;
StructuredBuffer<uint2> SRV_DecalClusterHeaders;
StructuredBuffer<uint> SRV_DecalClusterIndices;
// The maps of clustered decal materials (DecalTextureArray): base color (sRGB), normal (tangent xy), mask.
Texture2DArray<float4> SRV_DecalBaseColorArray;
Texture2DArray<float4> SRV_DecalNormalArray;
Texture2DArray<float4> SRV_DecalMaskArray;

float4 SampleDecalMap(Texture2DArray<float4> map, float slice, float2 uv, float2 uvDdx, float2 uvDdy)
{
    return map.SampleGrad(Global_trilinear_repeat_sampler, float3(uv, slice), uvDdx, uvDdy);
}

// The clustered decals reaching pixelCoord over the material surface, in draw order. positionDdx and positionDdy are the
// screen derivatives of positionWS, taken by the caller in uniform control flow (zero picks the top mip).
void ApplyClusteredDecals(uint2 pixelCoord, float viewDepth, float3 positionWS, float3 positionDdx, float3 positionDdy,
    uint renderingLayer, inout SurfaceData surface)
{
    if (g_DecalCount <= 0)
    {
        return;
    }

    SpatialClusterLoopState loop;
    SpatialBeginClusterLoop(pixelCoord, viewDepth, g_DecalCount,
        g_DecalClusterParams, g_DecalZSliceParams, SRV_DecalClusterHeaders, loop);

    uint decalIndex = 0;
    [loop]
    while (SpatialNextClusterItem(loop, SRV_DecalClusterIndices, decalIndex))
    {
        DecalRecord record = SRV_DecalRecords[decalIndex];
        if (((uint)record.layerAndAffect.x & renderingLayer) == 0u)
        {
            continue;
        }

        float4 position = float4(positionWS, 1.0);
        float3 boxPosition = float3(dot(record.worldToBox0, position), dot(record.worldToBox1, position), dot(record.worldToBox2, position));
        if (any(abs(boxPosition) > 0.5))
        {
            continue;
        }

        float3 rightWS = normalize(record.worldToBox0.xyz);
        float3 upWS = normalize(record.worldToBox1.xyz);
        float3 forwardWS = normalize(record.worldToBox2.xyz);
        float fade = 1.0;
        if (record.angleFade.z > 0.0)
        {
            fade = saturate(dot(surface.normalWS, upWS) * record.angleFade.x + record.angleFade.y);
        }

        // Projected uv as DecalProjectedUV, with its screen derivatives through the box transform.
        float2 uvScale = record.uvScaleBias.xy;
        float2 uv = (boxPosition.xz + 0.5) * uvScale + record.uvScaleBias.zw;
        float2 uvDdx = float2(dot(record.worldToBox0.xyz, positionDdx), dot(record.worldToBox2.xyz, positionDdx)) * uvScale;
        float2 uvDdy = float2(dot(record.worldToBox0.xyz, positionDdy), dot(record.worldToBox2.xyz, positionDdy)) * uvScale;

        // HLSL evaluates both sides of ?:, so each map is fetched under a branch.
        float4 baseSample = 1.0;
        if (record.mapSlices.x >= 0.0)
        {
            baseSample = SampleDecalMap(SRV_DecalBaseColorArray, record.mapSlices.x, uv, uvDdx, uvDdy);
        }
        if (record.baseColor.a * baseSample.a * fade <= 1e-4)
        {
            continue;
        }
        float4 maskSample = 1.0;
        if (record.mapSlices.z >= 0.0)
        {
            maskSample = SampleDecalMap(SRV_DecalMaskArray, record.mapSlices.z, uv, uvDdx, uvDdy);
        }
        float3 normalTS = float3(0.0, 0.0, 1.0);
        if (record.mapSlices.y >= 0.0)
        {
            // Stored as the unpacked tangent xy (* 0.5 + 0.5). As Core's UnpackNormalScale does for the drawn passes, z is
            // rebuilt from the unscaled xy and the scale applies to xy afterwards.
            float2 normalXY = SampleDecalMap(SRV_DecalNormalArray, record.mapSlices.y, uv, uvDdx, uvDdy).xy * 2.0 - 1.0;
            normalTS = float3(normalXY * record.materialParams.w, max(1.0e-16, sqrt(1.0 - saturate(dot(normalXY, normalXY)))));
        }

        DecalLook look = ComposeDecalLook(record.baseColor, baseSample, maskSample, normalTS, rightWS, forwardWS, upWS,
            record.materialParams.x, record.materialParams.y, record.materialParams.z, fade, (uint)record.layerAndAffect.y);
        BlendDecalLook(look, surface);
    }
}
#endif

#endif
