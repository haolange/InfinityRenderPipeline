#ifndef INFINITY_GLOBAL_ILLUMINATION_COMMON_INCLUDED
#define INFINITY_GLOBAL_ILLUMINATION_COMMON_INCLUDED

// Shared definitions of the global illumination solver and its receivers. Every encoding here mirrors the engine-free core
// (Runtime/GlobalIllumination/Core): ProbeDirections, RatioEncoding, PageAddress, BrickLayout, SurfelRecord packing.

#include "GlobalIlluminationRecords.hlsl"

#define GI_PAGE_SIZE 32.0
#define GI_TABLE_SIZE uint3(64, 32, 64)
#define GI_PROBES_PER_AXIS 5u
#define GI_PROBES_PER_BRICK 125u
#define GI_ROTATION_COUNT 8u
#define GI_GOLDEN_ANGLE 2.39996322972865332
#define GI_INV_PI 0.31830988618379067154
#define GI_SURFEL_STATE_WIDTH 4096u
#define GI_MAX_DEPENDENCIES 31u
#define GI_DEPENDENCY_STRIDE 32u
#define GI_MAX_RUNS_PER_PAGE 64u

// GlobalIlluminationUniform (Runtime/GlobalIllumination/GlobalIlluminationUniform.cs), bound globally once per render call
// and by the solver's passes.
cbuffer GlobalIlluminationUniform
{
    // x = 1 / page size, y = index resolution, z = finest brick size, w = finest probe spacing.
    float4 pageParams;
    // xyz = 1 / brick atlas size in texels, w = gather direction count.
    float4 atlasParams;
    // xyz = brick atlas size in bricks, w = level count.
    uint4 atlasBricks;
    // x = normal bias, y = view bias (in finest spacings), z = 1 when receivers sample the field, w = frame index.
    float4 biasParams;
};

// ---- Addressing --------------------------------------------------------------------------------------------------------

int3 PageCoordOf(float3 positionWS) { return (int3)floor(positionWS * pageParams.x); }

float3 PageOrigin(int3 coord) { return (float3)coord * GI_PAGE_SIZE; }

int3 UnpackPageCoord(uint packed)
{
    int3 value = int3(packed & 1023u, (packed >> 10) & 1023u, (packed >> 20) & 1023u);
    return value - (int3)((value & 512) << 1);
}

// PageAddress.Tag: the coordinate bits the toroidal table texel does not hold.
uint PageTag(int3 coord)
{
    uint3 c = (uint3)coord;
    return ((c.x >> 6) & 15u) | (((c.y >> 5) & 31u) << 4) | (((c.z >> 6) & 15u) << 9);
}

// The page slot of a table entry, or -1 when the texel holds no page or another page.
int PageSlotOf(uint entry, int3 coord)
{
    uint slotPlusOne = entry & 0xFFFu;
    return slotPlusOne != 0u && ((entry >> 12) & 0x1FFFu) == PageTag(coord) ? (int)slotPlusOne - 1 : -1;
}

uint3 PageTableTexel(int3 coord) { return (uint3)coord & (GI_TABLE_SIZE - 1u); }

uint PackPageCoord(int3 coord) { uint3 c = (uint3)coord & 1023u; return c.x | (c.y << 10) | (c.z << 20); }

uint3 BrickAtlasOrigin(uint slot)
{
    return uint3(slot % atlasBricks.x, (slot / atlasBricks.x) % atlasBricks.y, slot / (atlasBricks.x * atlasBricks.y)) * GI_PROBES_PER_AXIS;
}

uint3 ProbeLocal(uint probe) { return uint3(probe % 5u, (probe / 5u) % 5u, probe / 25u); }

uint PackTexel(uint3 texel) { return texel.x | (texel.y << 10) | (texel.z << 20); }

uint3 UnpackTexel(uint packed) { return uint3(packed & 1023u, (packed >> 10) & 1023u, (packed >> 20) & 1023u); }

uint2 SurfelStateTexel(uint index) { return uint2(index % GI_SURFEL_STATE_WIDTH, index / GI_SURFEL_STATE_WIDTH); }

// ProbeBrickRecord.packed: bits 0-11 page slot, 12-14 level, 15-29 origin index cell.
uint BrickPageSlot(ProbeBrickRecord brick) { return brick.packed & 0xFFFu; }
uint BrickLevel(ProbeBrickRecord brick) { return (brick.packed >> 12) & 7u; }
uint3 BrickOriginCell(ProbeBrickRecord brick) { return uint3((brick.packed >> 15) & 31u, (brick.packed >> 20) & 31u, (brick.packed >> 25) & 31u); }

// ---- Gather directions (ProbeDirections) -------------------------------------------------------------------------------

float3 FibonacciDirection(uint index, uint count)
{
    float z = 1.0 - (2.0 * index + 1.0) / count;
    float radius = sqrt(max(0.0, 1.0 - z * z));
    float phi = index * GI_GOLDEN_ANGLE;
    return float3(radius * cos(phi), radius * sin(phi), z);
}

float3 RotateGatherDirection(float3 direction, uint rotation)
{
    float3 axis = FibonacciDirection(rotation, GI_ROTATION_COUNT);
    float angle = GI_GOLDEN_ANGLE * (rotation + 1);
    float c = cos(angle), s = sin(angle);
    return direction * c + cross(axis, direction) * s + axis * (dot(axis, direction) * (1.0 - c));
}

uint LatticeRotation(int3 lattice)
{
    uint3 l = (uint3)lattice;
    uint hash = l.x * 73856093u ^ l.y * 19349663u ^ l.z * 83492791u;
    hash ^= hash >> 16;
    hash *= 0x85EBCA6Bu;
    hash ^= hash >> 13;
    hash *= 0xC2B2AE35u;
    hash ^= hash >> 16;
    return hash & (GI_ROTATION_COUNT - 1u);
}

// ---- Encodings ---------------------------------------------------------------------------------------------------------

// RatioEncoding: the stored UNorm of a ratio in [-1, 1] with the texel's spatial dither, and its decode (zero is exact).
float GatherDitherOffset(uint3 texel)
{
    float2 pixel = float2(texel.x + texel.z * 17u, texel.y + texel.z * 17u) + 0.5;
    float inner = frac(pixel.x * 0.06711056 + pixel.y * 0.00583715);
    return frac(52.9829189 * inner) - 0.5;
}

float EncodeRatio(float ratio, float dither)
{
    float value = 127.0 * clamp(ratio, -1.0, 1.0) + 127.0;
    value = value > 0.0 ? value + dither : value;
    return clamp(round(value), 0.0, 254.0) / 255.0;
}

float3 DecodeRatio(float3 stored) { return stored * (255.0 / 127.0) - 1.0; }

// The channel's ratio vector L1 / L0, clamped to length 1.
float3 FirstOrderRatio(float3 firstOrder, float zeroOrder)
{
    float3 ratio = firstOrder / max(zeroOrder, 1e-6);
    float lengthSquared = dot(ratio, ratio);
    return lengthSquared > 1.0 ? ratio * rsqrt(lengthSquared) : ratio;
}

float3 DecodeOctahedral(float2 e)
{
    float3 n = float3(e, 1.0 - abs(e.x) - abs(e.y));
    if (n.z < 0.0)
    {
        n.xy = (1.0 - abs(n.yx)) * float2(n.x >= 0.0 ? 1.0 : -1.0, n.y >= 0.0 ? 1.0 : -1.0);
    }
    return normalize(n);
}

float SNorm16(uint bits) { return max(-1.0, (float)((int)(bits << 16) >> 16) / 32767.0); }
float SNorm8(uint bits) { return max(-1.0, (float)((int)(bits << 24) >> 24) / 127.0); }

float3 SurfelPosition(SurfelRecord surfel, int3 page)
{
    float3 local = float3(surfel.positionXY & 0xFFFFu, surfel.positionXY >> 16, surfel.positionZRadius & 0xFFFFu) / 65535.0;
    return PageOrigin(page) + local * GI_PAGE_SIZE;
}

float SurfelRadius(SurfelRecord surfel) { return (surfel.positionZRadius >> 16) / 65535.0 * SURFEL_RADIUS_RANGE; }

float3 SurfelNormal(SurfelRecord surfel) { return DecodeOctahedral(float2(SNorm16(surfel.normalOct & 0xFFFFu), SNorm16(surfel.normalOct >> 16))); }

float4 SurfelSkyTransfer(SurfelRecord surfel)
{
    uint t = surfel.skyTransfer;
    return float4(SNorm8(t & 0xFFu), SNorm8((t >> 8) & 0xFFu), SNorm8((t >> 16) & 0xFFu), SNorm8(t >> 24)) * SURFEL_SKY_TRANSFER_SCALE;
}

// R11G11B10 unsigned float bits (PackedRadiance) to radiance.
float3 DecodePackedRadiance(uint bits)
{
    uint3 channel = uint3(bits & 0x7FFu, (bits >> 11) & 0x7FFu, bits >> 22);
    uint3 exponent = channel >> uint3(6, 6, 5);
    uint3 mantissa = channel & uint3(63, 63, 31);
    float3 scale = float3(64.0, 64.0, 32.0);
    float3 normal = exp2((float3)exponent - 15.0) * (1.0 + mantissa / scale);
    float3 subnormal = exp2(-14.0) * (mantissa / scale);
    return exponent == 0u ? subnormal : normal;
}

// ---- Probe sources ------------------------------------------------------------------------------------------------------

bool IsSurfelSource(uint source) { return source < PROBE_SOURCE_ABSORB; }
uint SourceSurfel(uint source) { return source & 0xFFFFFu; }
uint SourceDependency(uint source) { return (source >> 20) & 0xFFu; }

#endif
