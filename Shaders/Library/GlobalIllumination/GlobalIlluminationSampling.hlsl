#ifndef INFINITY_GLOBAL_ILLUMINATION_SAMPLING_INCLUDED
#define INFINITY_GLOBAL_ILLUMINATION_SAMPLING_INCLUDED

// The receivers' sample of the global illumination field (BakedLighting.hlsl under GLOBAL_ILLUMINATION_L1): the biased
// position finds its page (a table entry is trusted only when the slot's page record has the same coordinate and shades),
// its brick through the page index, and interpolates the probes' radiance moments. The moments are linear in radiance, so a
// Fast cell filters them trilinearly in hardware and a Boundary cell blends its 8 corner probes in the same space, weighted
// by validity, the Chebyshev bound of each probe's hit distance moments toward the receiver and normal facing; walls
// that keep the cell's probes apart (CellWallRecord) hide the ones behind them. A Boundary cell whose every weight is zero has no probe that may be seen from the receiver: it reads no light from the field rather
// than interpolate through the wall that cut the probes off.

#include "../Common.hlsl"
#include "GlobalIlluminationCommon.hlsl"

Texture3D<uint> SRV_GlobalIlluminationPageTable;
StructuredBuffer<ProbePageRecord> SRV_GlobalIlluminationPages;
StructuredBuffer<uint> SRV_GlobalIlluminationIndex;
StructuredBuffer<ProbeBrickRecord> SRV_GlobalIlluminationBricks;
StructuredBuffer<CellWallRecord> SRV_GlobalIlluminationCellWalls;
Texture3D<float4> SRV_ProbeRadianceRed;
Texture3D<float4> SRV_ProbeRadianceGreen;
Texture3D<float4> SRV_ProbeRadianceBlue;
Texture3D<float4> SRV_ProbeStatic;
Texture2D<float2> SRV_ProbeDepth;

// An absent cell allows the sky. A resident but unseen cell blocks it.
#define GI_CELL_ABSENT 0u
#define GI_CELL_FAST 1u
#define GI_CELL_BOUNDARY 2u
#define GI_CELL_UNSEEN 3u

struct GlobalIlluminationSample
{
    ProbeMoments moments;
    uint cellClass;
};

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

// CellWallRecord.Readable: the corners a receiver may read, at a position in probe spacings from the brick's origin.
uint InFrontOfWall(uint normalBits, uint offsetBits, float3 position)
{
    float3 normal = DecodeOctahedral(float2(SNorm16(normalBits & 0xFFFFu), SNorm16(normalBits >> 16)));
    return offsetBits != 0u && dot(normal, position) > asfloat(offsetBits) - CELL_WALL_OFFSET_BIAS ? 1u : 0u;
}

uint ReadableCorners(CellWallRecord wall, float3 position)
{
    if (wall.offset0 == 0u)
    {
        return 0xFFu;
    }
    uint part = InFrontOfWall(wall.normal0, wall.offset0, position) + 2u * InFrontOfWall(wall.normal1, wall.offset1, position)
        + 4u * InFrontOfWall(wall.normal2, wall.offset2, position);
    return ((part < 4u ? wall.readableLow : wall.readableHigh) >> (8u * (part & 3u))) & 0xFFu;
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
    if (slot < 0 || (uint)slot >= frameParams.y)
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
    bool walls = false;
    if (!allFast)
    {
        ProbeBrickRecord brick = SRV_GlobalIlluminationBricks[brickSlot];
        boundary = cellBit < 32u ? ((brick.boundaryLow >> cellBit) & 1u) != 0u : ((brick.boundaryHigh >> (cellBit - 32u)) & 1u) != 0u;
        walls = (brick.packed & PROBE_BRICK_WALLS) != 0u;
    }

    if (boundary)
    {
        // The corners the receiver may read: all but those a wall of the cell keeps from it.
        uint readable = 0xFFu;
        if (walls)
        {
            readable = ReadableCorners(SRV_GlobalIlluminationCellWalls[brickSlot * 64u + cellBit], uvw);
        }
        float3 base = (float3)brickCell;
        float3 f = uvw - base;
        float3 brickOriginWS = PageOrigin(coord) + brickOrigin;
        float totalWeight = 0.0;
        [unroll]
        for (uint corner = 0; corner < 8u; ++corner)
        {
            if (((readable >> corner) & 1u) == 0u)
            {
                continue;
            }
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
        result.cellClass = totalWeight > 1e-5 ? GI_CELL_BOUNDARY : GI_CELL_UNSEEN;
        result.moments.red *= inverse;
        result.moments.green *= inverse;
        result.moments.blue *= inverse;
        return true;
    }

    result.cellClass = GI_CELL_FAST;
    float3 uv = ((float3)atlasOrigin + 0.5 + uvw) * atlasParams.xyz;
    result.moments.red = SRV_ProbeRadianceRed.SampleLevel(Global_bilinear_clamp_sampler, uv, 0);
    result.moments.green = SRV_ProbeRadianceGreen.SampleLevel(Global_bilinear_clamp_sampler, uv, 0);
    result.moments.blue = SRV_ProbeRadianceBlue.SampleLevel(Global_bilinear_clamp_sampler, uv, 0);
    return true;
}

// Low-frequency radiance in the reflection direction (SphericalBasis). A fully occluded cell
// has zero moments and still owns the residual weight, so it cannot expose the sky.
bool TryEvaluateFieldRadiance(GlobalIlluminationSample field, float3 direction, out float3 radiance)
{
    float4 basis = float4(1.0, 3.0 * direction);
    radiance = max(float3(dot(field.moments.red, basis), dot(field.moments.green, basis),
        dot(field.moments.blue, basis)), 0.0);
    return field.cellClass != GI_CELL_ABSENT;
}

// E / pi for a normal, never negative (EvaluateProbeMoments).
float3 EvaluateGlobalIllumination(GlobalIlluminationSample sample, float3 normalWS)
{
    return EvaluateProbeMoments(sample.moments, normalWS);
}

#endif
