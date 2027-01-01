#ifndef INFINITY_SCENE_ACCELERATION_INCLUDED
#define INFINITY_SCENE_ACCELERATION_INCLUDED

#include "Packages/com.unity.render-pipelines.core/Runtime/UnifiedRayTracing/TraceRayAndQueryHit.hlsl"

// Each shader binds one scene. Use the bare Core RP Bindings.hlsl suffixes so that
// SetAccelerationStructure can use an empty prefix without allocating a combined name.
#if defined(UNIFIED_RT_BACKEND_HARDWARE)
RaytracingAccelerationStructure accelStruct;
#elif defined(UNIFIED_RT_BACKEND_COMPUTE)
StructuredBuffer<BvhNode> bvh;
StructuredBuffer<BvhNode> bottomBvhs;
StructuredBuffer<uint4> bottomBvhLeaves;
StructuredBuffer<InstanceInfo> instanceInfos;
StructuredBuffer<uint> vertexBuffer;
#endif

UnifiedRT::RayTracingAccelStruct GetSceneAcceleration()
{
#if defined(UNIFIED_RT_BACKEND_HARDWARE)
    return UnifiedRT::GetAccelStruct(accelStruct);
#elif defined(UNIFIED_RT_BACKEND_COMPUTE)
    return UnifiedRT::GetAccelStruct(bvh, bottomBvhs, bottomBvhLeaves, instanceInfos, vertexBuffer);
#endif
}

#endif
