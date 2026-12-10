#ifndef INFINITY_GLOBAL_ILLUMINATION_SAMPLING_INCLUDED
#define INFINITY_GLOBAL_ILLUMINATION_SAMPLING_INCLUDED

// The receivers' sample of the global illumination field (BakedLighting.hlsl under GLOBAL_ILLUMINATION_L1): the biased
// position finds its page (a table entry is trusted only when the slot's page record has the same coordinate and shades),
// its brick through the page index, and interpolates L0 and the L1 / L0 ratios. A Fast cell interpolates trilinearly in
// hardware; a Boundary cell weights its 8 corner probes by validity, directional depth and normal facing, and falls back to
// trilinear when every weight is zero (the same probes, not another source).

#include "../Common.hlsl"
#include "GlobalIlluminationCommon.hlsl"

Texture3D<uint> SRV_GlobalIlluminationPageTable;
StructuredBuffer<ProbePageRecord> SRV_GlobalIlluminationPages;
StructuredBuffer<uint> SRV_GlobalIlluminationIndex;
StructuredBuffer<ProbeBrickRecord> SRV_GlobalIlluminationBricks;
Texture3D<float3> SRV_ProbeL0;
Texture3D<float4> SRV_ProbeL1X;
Texture3D<float4> SRV_ProbeL1Y;
Texture3D<float4> SRV_ProbeL1Z;
Texture3D<float4> SRV_ProbeStatic;
Texture2D<float> SRV_ProbeDepth;

struct GlobalIlluminationSample
{
    float3 zeroOrder;
    // Interpolated L1 / L0 ratio per axis: rgb = the three color channels.
    float3 ratioX;
    float3 ratioY;
    float3 ratioZ;
};

float2 EncodeProbeOctahedral(float3 direction)
{
    direction /= abs(direction.x) + abs(direction.y) + abs(direction.z);
    float2 e = direction.xy;
    if (direction.z < 0.0)
    {
        e = (1.0 - abs(direction.yx)) * float2(direction.x >= 0.0 ? 1.0 : -1.0, direction.y >= 0.0 ? 1.0 : -1.0);
    }
    return e * 0.5 + 0.5;
}

// The mean free distance of a probe toward a direction, in meters (ProbeDepth stores distance / (2 sqrt3 spacing)).
float ProbeDepthToward(uint globalProbe, float3 direction, float spacing)
{
    uint2 origin = uint2(globalProbe % 1024u, globalProbe / 1024u) * 4u;
    uint2 texel = min((uint2)(EncodeProbeOctahedral(direction) * 4.0), 3u);
    return SRV_ProbeDepth[origin + texel] * (2.0 * 1.7320508 * spacing);
}

void FetchProbe(uint3 texel, out float3 zeroOrder, out float3 ratioX, out float3 ratioY, out float3 ratioZ)
{
    zeroOrder = SRV_ProbeL0[texel];
    ratioX = SRV_ProbeL1X[texel].rgb;
    ratioY = SRV_ProbeL1Y[texel].rgb;
    ratioZ = SRV_ProbeL1Z[texel].rgb;
}

bool SampleGlobalIllumination(float3 positionWS, float3 normalWS, float3 viewDirWS, out GlobalIlluminationSample result)
{
    result = (GlobalIlluminationSample)0;
    if (biasParams.z == 0.0)
    {
        return false;
    }
    float finestSpacing = pageParams.w;
    float3 position = positionWS + normalWS * (biasParams.x * finestSpacing) + viewDirWS * (biasParams.y * finestSpacing);
    int3 coord = PageCoordOf(position);
    int slot = PageSlotOf(SRV_GlobalIlluminationPageTable[PageTableTexel(coord)], coord);
    // A table texel no upload has written holds whatever the texture was created with: its slot may lie outside the
    // page records, and the record check below rejects every other stale entry.
    uint pageCapacity, pageStride;
    SRV_GlobalIlluminationPages.GetDimensions(pageCapacity, pageStride);
    if (slot < 0 || (uint)slot >= pageCapacity)
    {
        return false;
    }
    ProbePageRecord page = SRV_GlobalIlluminationPages[slot];
    if ((page.flags & PROBE_PAGE_SHADING_RESIDENT) == 0 || page.coordPacked != PackPageCoord(coord))
    {
        return false;
    }
    float3 local = position - PageOrigin(coord);
    uint resolution = (uint)pageParams.y;
    uint3 cell = min((uint3)max(local / pageParams.z, 0.0), resolution - 1u);
    uint entry = SRV_GlobalIlluminationIndex[page.indexBase + (cell.z * resolution + cell.y) * resolution + cell.x];
    if ((entry & 0xFFFFFu) == 0u)
    {
        return false;
    }
    uint brickSlot = (entry & 0xFFFFFu) - 1u;
    uint level = (entry >> 20) & 7u;
    bool allFast = (entry & (1u << 23)) != 0u;
    float brickSize = pageParams.z * (float)(1u << level);
    float spacing = brickSize * 0.25;
    float3 brickOrigin = floor(local / brickSize) * brickSize;
    float3 uvw = clamp((local - brickOrigin) / spacing, 0.0, 4.0);
    uint3 atlasOrigin = BrickAtlasOrigin(brickSlot);

    uint3 brickCell = min((uint3)uvw, 3u);
    uint cellBit = brickCell.x + 4u * (brickCell.y + 4u * brickCell.z);
    bool boundary = false;
    if (!allFast)
    {
        ProbeBrickRecord brick = SRV_GlobalIlluminationBricks[brickSlot];
        boundary = cellBit < 32u ? ((brick.boundaryLow >> cellBit) & 1u) != 0u : ((brick.boundaryHigh >> (cellBit - 32u)) & 1u) != 0u;
    }

    if (boundary)
    {
        float3 base = (float3)brickCell;
        float3 f = uvw - base;
        float3 brickOriginWS = PageOrigin(coord) + brickOrigin;
        float totalWeight = 0.0;
        [unroll]
        for (uint corner = 0; corner < 8u; ++corner)
        {
            uint3 offset = uint3(corner & 1u, (corner >> 1) & 1u, corner >> 2);
            float3 w3 = offset != 0u ? f : 1.0 - f;
            uint3 probeLocal = brickCell + offset;
            uint3 texel = atlasOrigin + probeLocal;
            float4 probeStatic = SRV_ProbeStatic[texel];
            float3 cornerWS = brickOriginWS + ((float3)probeLocal + probeStatic.xyz) * spacing;
            float3 toCorner = cornerWS - position;
            float distance = length(toCorner);
            float3 direction = distance > 1e-4 ? toCorner / distance : normalWS;
            uint globalProbe = brickSlot * GI_PROBES_PER_BRICK + probeLocal.x + 5u * (probeLocal.y + 5u * probeLocal.z);
            float depth = ProbeDepthToward(globalProbe, -direction, spacing);
            float weight = w3.x * w3.y * w3.z * saturate(probeStatic.w)
                * saturate((depth + 0.25 * spacing - distance) / (0.5 * spacing))
                * saturate(dot(direction, normalWS) + 0.2);
            float3 zeroOrder, ratioX, ratioY, ratioZ;
            FetchProbe(texel, zeroOrder, ratioX, ratioY, ratioZ);
            result.zeroOrder += weight * zeroOrder;
            result.ratioX += weight * ratioX;
            result.ratioY += weight * ratioY;
            result.ratioZ += weight * ratioZ;
            totalWeight += weight;
        }
        if (totalWeight > 1e-5)
        {
            float inverse = 1.0 / totalWeight;
            result.zeroOrder *= inverse;
            result.ratioX = DecodeRatio(result.ratioX * inverse);
            result.ratioY = DecodeRatio(result.ratioY * inverse);
            result.ratioZ = DecodeRatio(result.ratioZ * inverse);
            return true;
        }
    }

    float3 uv = ((float3)atlasOrigin + 0.5 + uvw) * atlasParams.xyz;
    result.zeroOrder = SRV_ProbeL0.SampleLevel(Global_bilinear_clamp_sampler, uv, 0);
    result.ratioX = DecodeRatio(SRV_ProbeL1X.SampleLevel(Global_bilinear_clamp_sampler, uv, 0).rgb);
    result.ratioY = DecodeRatio(SRV_ProbeL1Y.SampleLevel(Global_bilinear_clamp_sampler, uv, 0).rgb);
    result.ratioZ = DecodeRatio(SRV_ProbeL1Z.SampleLevel(Global_bilinear_clamp_sampler, uv, 0).rgb);
    return true;
}

// E / pi for a normal: L0 + 2 L1.n per channel with L1 = ratio * L0, never negative.
float3 EvaluateGlobalIllumination(GlobalIlluminationSample sample, float3 normalWS)
{
    float3 firstOrder = sample.ratioX * normalWS.x + sample.ratioY * normalWS.y + sample.ratioZ * normalWS.z;
    return max(sample.zeroOrder * (1.0 + 2.0 * firstOrder), 0.0);
}

#endif
