#ifndef INFINITY_GLOBAL_ILLUMINATION_SAMPLING_INCLUDED
#define INFINITY_GLOBAL_ILLUMINATION_SAMPLING_INCLUDED

// The receivers' sample of the global illumination field (BakedLighting.hlsl under GLOBAL_ILLUMINATION_L1): the biased
// position finds its page (a table entry is trusted only when the slot's page record has the same coordinate and shades),
// its brick through the page index, and interpolates the probes' radiance moments. The moments are linear in radiance, so a
// Fast cell filters them trilinearly in hardware and a Boundary cell blends its 8 corner probes in the same space, weighted
// by validity, the Chebyshev bound of each probe's hit distance moments toward the receiver and normal facing. A Boundary
// cell whose every weight is zero has no probe that may be seen from the receiver: it reads no light from the field rather
// than interpolate through the wall that cut the probes off.

#include "../Common.hlsl"
#include "GlobalIlluminationCommon.hlsl"

Texture3D<uint> SRV_GlobalIlluminationPageTable;
StructuredBuffer<ProbePageRecord> SRV_GlobalIlluminationPages;
StructuredBuffer<uint> SRV_GlobalIlluminationIndex;
StructuredBuffer<ProbeBrickRecord> SRV_GlobalIlluminationBricks;
Texture3D<float4> SRV_ProbeRadianceRed;
Texture3D<float4> SRV_ProbeRadianceGreen;
Texture3D<float4> SRV_ProbeRadianceBlue;
Texture3D<float4> SRV_ProbeStatic;
Texture2D<float2> SRV_ProbeDepth;

struct GlobalIlluminationSample
{
    ProbeMoments moments;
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

// The probability-bound visibility of a point at `distance` meters from a probe toward `direction`: 1 within the mean hit
// distance, else Chebyshev's upper bound var / (var + (d - mean)^2), sharpened by a cube. ProbeDepth stores the mean and
// the mean square of distance / (2 sqrt3 spacing).
float ProbeVisibilityToward(uint globalProbe, float3 direction, float distance, float spacing)
{
    uint2 origin = uint2(globalProbe % 1024u, globalProbe / 1024u) * 4u;
    uint2 texel = min((uint2)(EncodeProbeOctahedral(direction) * 4.0), 3u);
    float2 moments = SRV_ProbeDepth[origin + texel];
    float range = 2.0 * 1.7320508 * spacing;
    // A receiver a quarter spacing past the mean still counts as seen: the probe lattice cannot resolve less.
    float d = max(distance - 0.25 * spacing, 0.0) / range;
    if (d <= moments.x)
    {
        return 1.0;
    }
    // The floor covers the 8-bit quantization of both moments.
    float variance = max(moments.y - moments.x * moments.x, 2e-4);
    float excess = d - moments.x;
    float bound = variance / (variance + excess * excess);
    return bound * bound * bound;
}

ProbeMoments FetchProbe(uint3 texel)
{
    ProbeMoments moments;
    moments.red = SRV_ProbeRadianceRed[texel];
    moments.green = SRV_ProbeRadianceGreen[texel];
    moments.blue = SRV_ProbeRadianceBlue[texel];
    return moments;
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
            float weight = w3.x * w3.y * w3.z * saturate(probeStatic.w)
                * ProbeVisibilityToward(globalProbe, -direction, distance, spacing)
                * saturate(dot(direction, normalWS) + 0.2);
            AccumulateProbeMoments(result.moments, FetchProbe(texel), weight);
            totalWeight += weight;
        }
        float inverse = totalWeight > 1e-5 ? 1.0 / totalWeight : 0.0;
        result.moments.red *= inverse;
        result.moments.green *= inverse;
        result.moments.blue *= inverse;
        return true;
    }

    float3 uv = ((float3)atlasOrigin + 0.5 + uvw) * atlasParams.xyz;
    result.moments.red = SRV_ProbeRadianceRed.SampleLevel(Global_bilinear_clamp_sampler, uv, 0);
    result.moments.green = SRV_ProbeRadianceGreen.SampleLevel(Global_bilinear_clamp_sampler, uv, 0);
    result.moments.blue = SRV_ProbeRadianceBlue.SampleLevel(Global_bilinear_clamp_sampler, uv, 0);
    return true;
}

// E / pi for a normal: L0 + 2 L1.n per channel, never negative.
float3 EvaluateGlobalIllumination(GlobalIlluminationSample sample, float3 normalWS)
{
    return EvaluateProbeMoments(sample.moments, normalWS);
}

#endif
