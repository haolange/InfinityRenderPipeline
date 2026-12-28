#ifndef INFINITY_GLOBAL_ILLUMINATION_COMMON_INCLUDED
#define INFINITY_GLOBAL_ILLUMINATION_COMMON_INCLUDED

// Shared definitions of the global illumination solver and its receivers. Every encoding here mirrors the engine-free core
// (Runtime/GlobalIllumination/Core): ProbeDirections, ProbeCoefficientEncoding, PageAddress, BrickLayout, SurfelRecord and
// ProbeSourceReference packing.

#include "GlobalIlluminationRecords.hlsl"

#define GI_PAGE_SIZE 32.0
// PageAddress.SurfaceBias: how far a hit moves along its surface's normal before its page and cell are chosen.
#define GI_SURFACE_BIAS 0.0137
#define GI_TABLE_SIZE uint3(64, 32, 64)
#define GI_PROBES_PER_AXIS 5u
#define GI_PROBES_PER_BRICK 125u
#define GI_ROTATION_COUNT 8u
// GatherSamples: the rays per gather source, the sky's directions and the cluster levels.
#define GI_RAYS_PER_SOURCE 16u
#define GI_SKY_DIRECTION_COUNT 16u
#define GI_CLUSTER_LEVEL_COUNT 3u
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
    // xyz = 1 / brick atlas size in texels, w = gather sources per probe.
    float4 atlasParams;
    // xyz = brick atlas size in bricks, w = level count.
    uint4 atlasBricks;
    // x = normal bias, y = view bias (in finest spacings), z = 1 when receivers sample the field, w unused.
    float4 biasParams;
    // x = the module's solve index (exact: a runtime surfel's use stamp), yzw unused.
    uint4 frameParams;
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

// ProbeBrickRecord.packed: bits 0-11 page slot, 12-14 level, 15-29 origin index cell, 30 PROBE_BRICK_WALLS.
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

// The Murmur3 finalizer: the solver's one integer hash (lattice rotations, sample offsets, runtime surfel keys).
uint HashFinalize(uint value)
{
    value ^= value >> 16;
    value *= 0x85EBCA6Bu;
    value ^= value >> 13;
    value *= 0xC2B2AE35u;
    value ^= value >> 16;
    return value;
}

uint LatticeRotation(int3 lattice)
{
    uint3 l = (uint3)lattice;
    return HashFinalize(l.x * 73856093u ^ l.y * 19349663u ^ l.z * 83492791u) & (GI_ROTATION_COUNT - 1u);
}

// A surfel's albedo state texel (SurfelAlbedo, RGBA8): its diffuse reflectance clamped to 0.95 (every bounce loses at least
// 5 %), sRGB encoded. The material capture and the transport producer both write it.
float3 EncodeSurfelAlbedo(float3 reflectance)
{
    float3 value = clamp(reflectance, 0.0, 0.95);
    return value <= 0.0031308 ? value * 12.92 : 1.055 * pow(value, 1.0 / 2.4) - 0.055;
}

// ---- Probe radiance moments (ProbeCoefficientEncoding) ------------------------------------------------------------------

// One probe's moments: per color channel (L0, L1x, L1y, L1z), linear in radiance, so they interpolate and blend exactly.
struct ProbeMoments
{
    float4 red;
    float4 green;
    float4 blue;
};

// E / pi for a normal: per channel L0 + 2 L1.n and the zonal second order that L1 implies, without which a surface that faces
// away from a strong light evaluates below zero (SphericalBasis.IrradianceOverPi, ZH3).
float3 EvaluateProbeMoments(ProbeMoments moments, float3 normal)
{
    float3 zeroOrder = float3(moments.red.x, moments.green.x, moments.blue.x);
    float3 along = float3(dot(moments.red.yzw, normal), dot(moments.green.yzw, normal), dot(moments.blue.yzw, normal));
    float3 lengthSquared = float3(dot(moments.red.yzw, moments.red.yzw), dot(moments.green.yzw, moments.green.yzw), dot(moments.blue.yzw, moments.blue.yzw));
    float3 magnitude = max(sqrt(lengthSquared), 1e-12);
    float3 zonal = 0.0774597 / magnitude + 1.0062306 / max(zeroOrder, magnitude);
    return max(zeroOrder + 2.0 * along + zonal * (1.5 * along * along - 0.5 * lengthSquared), 0.0);
}

void AccumulateProbeMoments(inout ProbeMoments sum, ProbeMoments moments, float weight)
{
    sum.red += weight * moments.red;
    sum.green += weight * moments.green;
    sum.blue += weight * moments.blue;
}

// A direction's octahedral coordinate in [-1, 1]^2 (DecodeOctahedral's inverse).
float2 EncodeOctahedral(float3 direction)
{
    direction /= abs(direction.x) + abs(direction.y) + abs(direction.z);
    float2 e = direction.xy;
    if (direction.z < 0.0)
    {
        e = (1.0 - abs(direction.yx)) * float2(direction.x >= 0.0 ? 1.0 : -1.0, direction.y >= 0.0 ? 1.0 : -1.0);
    }
    return e;
}

// The octahedral coordinate in [0, 1]^2 of a probe's depth texels (4 x 4 per probe, ProbeDepth): written by the bake and the
// transport producer, read by receivers.
float2 EncodeProbeOctahedral(float3 direction) { return EncodeOctahedral(direction) * 0.5 + 0.5; }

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

// Radiance to R11G11B10 unsigned float bits, rounded to the nearest value (PackedRadiance.Encode).
uint EncodeRadianceChannel(float value, uint mantissaBits)
{
    float scale = (float)(1u << mantissaBits);
    float largest = (2.0 - 1.0 / scale) * 32768.0;
    value = clamp(value, 0.0, largest);
    float exponent = value > 0.0 ? max(floor(log2(value)), -14.0) : -14.0;
    float unit = exp2(exponent) / scale;
    // The implicit one of a normal value lies in the exponent field, which rounding up carries into.
    uint steps = (uint)round(value / unit);
    return min(steps + ((uint)(exponent + 14.0) << mantissaBits), (31u << mantissaBits) - 1u);
}

uint EncodePackedRadiance(float3 radiance)
{
    return EncodeRadianceChannel(radiance.r, 6u) | (EncodeRadianceChannel(radiance.g, 6u) << 11) | (EncodeRadianceChannel(radiance.b, 5u) << 22);
}

// ---- Probe sources ------------------------------------------------------------------------------------------------------

// ProbeSourceReference's fields. A cooked surfel is named by its index in its page, a cluster by its index among its page's
// clusters, a runtime surfel by its slot after the page's cooked surfels and the slot's generation.
bool IsSurfaceSource(uint source) { return (source & 0x80000000u) == 0u; }
bool IsRuntimeSurfelSource(uint source) { return (source & 0xC0000000u) == 0x40000000u; }
bool IsClusterSource(uint source) { return (source & 0xA0000000u) == 0x20000000u; }
uint SourceIndex(uint source) { return source & 0xFFFFFu; }
uint SourceRuntimeSlot(uint source) { return source & 0xFFFu; }
uint SourceGeneration(uint source) { return (source >> 12) & 0x3Fu; }
uint SourceDependency(uint source) { return (source >> 20) & 0x1Fu; }

uint MakeSurfelSource(uint surfel, uint dependency) { return (surfel & 0xFFFFFu) | (dependency << 20); }

uint MakeClusterSource(uint cluster, uint dependency) { return 0x20000000u | (cluster & 0xFFFFFu) | (dependency << 20); }

uint MakeRuntimeSource(uint slot, uint dependency, uint generation)
{
    return 0x40000000u | (slot & 0xFFFu) | (generation << 12) | (dependency << 20);
}

// ProbeSourceRecord.rays: count, mean direction and its length.
float SourceRayCount(ProbeSourceRecord source) { return (float)((source.rays & 1023u) + 1u); }
float3 SourceDirection(ProbeSourceRecord source) { return DecodeOctahedral(float2((source.rays >> 10) & 255u, (source.rays >> 18) & 255u) / 255.0 * 2.0 - 1.0); }
float SourceSpread(ProbeSourceRecord source) { return (float)(source.rays >> 26) / 63.0; }

ProbeSourceRecord MakeSourceRecord(uint reference, uint rayCount, float3 directionSum)
{
    float len = length(directionSum);
    float2 octahedral = len > 1e-6 ? EncodeOctahedral(directionSum / len) : 0.0;
    uint2 packed = (uint2)clamp(round((octahedral * 0.5 + 0.5) * 255.0), 0.0, 255.0);
    ProbeSourceRecord record;
    record.reference = reference;
    record.rays = min(rayCount - 1u, 1023u) | (packed.x << 10) | (packed.y << 18) | ((uint)clamp(round(len / rayCount * 63.0), 0.0, 63.0) << 26);
    return record;
}

// SurfelClusterRecord.parent: the next larger cluster and its level.
uint ParentCluster(uint parent) { return (parent & 0xFFFFFu) - 1u; }
uint ParentLevel(uint parent) { return parent >> 20; }

// GatherSamples.ClusterLevel.
uint ClusterLevel(float distance, float clusterDistance)
{
    return distance <= clusterDistance ? 0u : (distance <= 2.0 * clusterDistance ? 1u : (distance <= 4.0 * clusterDistance ? 2u : GI_CLUSTER_LEVEL_COUNT));
}

// GatherSamples.SkyDirection.
uint NearestSkyDirection(float3 direction)
{
    uint nearest = 0u;
    float best = -2.0;
    for (uint i = 0; i < GI_SKY_DIRECTION_COUNT; ++i)
    {
        float alignment = dot(direction, FibonacciDirection(i, GI_SKY_DIRECTION_COUNT));
        if (alignment > best)
        {
            best = alignment;
            nearest = i;
        }
    }
    return nearest;
}

#endif
