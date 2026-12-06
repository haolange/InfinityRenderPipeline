#ifndef INFINITY_REFLECTION_PROBE
#define INFINITY_REFLECTION_PROBE
// Spatially indexed reflection probes built on SpatialClusterList + SpatialGeometry: probes are stored in priority order
// (higher importance, then smaller volume; C# ReflectionProbePriority) inside each 3D frustum cluster and blended front
// to back until weight reaches 1, leaving the remainder for the sky.
#include "../Common.hlsl"
#include "../Lighting.hlsl"
#include "../Spatial/SpatialClusterList.hlsl"
#include "ReflectionProjection.hlsl"

// C# ReflectionUniform (Runtime/Reflection/ReflectionContext.cs, GPU-RECORD marker).
cbuffer ReflectionUniform
{
    float4 g_ReflectionClusterParams;
    float4 g_ReflectionZSliceParams;
    int g_ReflectionProbeCount;
    int g_ReflectionPadding0;
    int g_ReflectionPadding1;
    int g_ReflectionPadding2;
};

StructuredBuffer<ReflectionProbeRecord> SRV_ReflectionProbes;
StructuredBuffer<uint2> SRV_ProbeClusterHeaders;
StructuredBuffer<uint> SRV_ProbeClusterIndices;
#if defined(INFINITY_REFLECTION_PROBES)
Texture2DArray<float4> SRV_ReflectionProbeAtlas;
#endif

void BeginProbeLoop(uint2 pixelCoord, float viewDepth, out SpatialClusterLoopState loop)
{
    SpatialBeginClusterLoop(pixelCoord, viewDepth, g_ReflectionProbeCount,
        g_ReflectionClusterParams, g_ReflectionZSliceParams, SRV_ProbeClusterHeaders, loop);
}

// Probes come out in list order (lowest index first), which is the blending priority.
bool NextProbe(inout SpatialClusterLoopState loop, out uint probeIndex)
{
    return SpatialNextClusterItem(loop, SRV_ProbeClusterIndices, probeIndex);
}

#if defined(INFINITY_REFLECTION_PROBES)
// Specular radiance from the probes reaching pixelCoord, and their total weight (0..1). The caller adds the sky times
// (1 - weight).
float3 EvaluateReflectionProbes(float3 positionWS, float3 reflectionWS, float roughness, uint2 pixelCoord, float viewDepth, out float weight)
{
    float3 radiance = 0;
    weight = 0;
    SpatialClusterLoopState loop;
    BeginProbeLoop(pixelCoord, viewDepth, loop);
    uint probeIndex;
    [loop]
    while (weight < 0.999 && NextProbe(loop, probeIndex))
    {
        ReflectionProbeRecord probe = SRV_ReflectionProbes[probeIndex];
        float3 boxPosition = ReflectionBoxPosition(probe, positionWS);
        float influence = ReflectionInfluenceWeight(probe, boxPosition) * (1.0 - saturate(probe.projection.w));
        if (influence <= 0) continue;
        float3 direction = ReflectionProjectDirection(probe, boxPosition, ReflectionBoxDirection(probe, reflectionWS));
        float contribution = influence * (1.0 - weight);
        radiance += SampleReflectionAtlas(SRV_ReflectionProbeAtlas, probe, direction, roughness) * contribution;
        weight += contribution;
    }
    return radiance;
}
#endif

// Specular environment: probes in priority order, the sky (already sampled by the caller) for the remainder.
float3 BlendReflectionProbesWithSky(float3 positionWS, float3 reflectionWS, float roughness, uint2 pixelCoord, float viewDepth, float3 sky)
{
#if defined(INFINITY_REFLECTION_PROBES)
    float weight;
    float3 probes = EvaluateReflectionProbes(positionWS, reflectionWS, roughness, pixelCoord, viewDepth, weight);
    return probes + sky * (1.0 - weight);
#else
    return sky;
#endif
}

#endif
