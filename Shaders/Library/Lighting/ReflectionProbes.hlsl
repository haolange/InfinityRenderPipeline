#ifndef INFINITY_REFLECTION_PROBE
#define INFINITY_REFLECTION_PROBE
// Spatially indexed reflection probes built on SpatialClusterList + SpatialGeometry: probes are stored in priority order
// (higher importance, then smaller volume; C# ReflectionProbePriority) inside each 3D frustum cluster and blended front
// to back until weight reaches 1, leaving the remainder for EnvironmentQuery.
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
    int g_ReflectionProbesEnabled;
    int g_ReflectionPadding1;
    int g_ReflectionPadding2;
};

StructuredBuffer<ReflectionProbeRecord> SRV_ReflectionProbes;
StructuredBuffer<uint2> SRV_ProbeClusterHeaders;
StructuredBuffer<uint> SRV_ProbeClusterIndices;
#if defined(INFINITY_REFLECTION_PROBES)
Texture2DArray<float4> SRV_ReflectionProbeAtlas;
StructuredBuffer<float4> SRV_ReflectionProbeMoments;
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
// Specular radiance from the probes reaching pixelCoord, and their total weight (0..1). The caller adds the residual radiance times
// (1 - weight).
float3 EvaluateReflectionProbes(float3 positionWS, float3 normalWS, float3 reflectionWS, float roughness, uint2 pixelCoord, float viewDepth, bool hasField, float localLuminance, out float weight)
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
        float influence = ReflectionInfluenceWeight(probe, boxPosition, normalWS) * (1.0 - saturate(probe.projection.w));
        if (influence <= 0) continue;
        float3 direction = ReflectionProjectDirection(probe, boxPosition, ReflectionBoxDirection(probe, reflectionWS));
        float contribution = influence * (1.0 - weight);
        float3 sampleDirection = ReflectionWorldDirection(probe, direction);
        float scale = 1;
        if (hasField)
        {
            float4 moments = SRV_ReflectionProbeMoments[(uint)probe.parameters.y / 6u];
            float3 unitDirection = sampleDirection * rsqrt(max(dot(sampleDirection, sampleDirection), 1e-12));
            scale = ReflectionNormalization(moments, unitDirection, localLuminance);
        }
        radiance += SampleReflectionAtlas(SRV_ReflectionProbeAtlas, probe, direction, roughness) * (contribution * scale);
        weight += contribution;
    }
    return radiance;
}
#endif

#endif
