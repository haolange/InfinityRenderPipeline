#ifndef INFINITY_RAY_TRACING_INSTANCES_INCLUDED
#define INFINITY_RAY_TRACING_INSTANCES_INCLUDED

// The ray tracing environment's instance table, indexed by a hit's instance ID (RayTracingInstanceRecord.cs).
struct RayTracingInstanceRecord
{
    uint layer;
    uint renderingLayerMask;
    uint surfelOwner;
};

#define RAY_TRACING_NO_SURFEL_OWNER 0xFFFFFFFFu
#define RAY_TRACING_MASK_ALL_INSTANCES 0x01u
#define RAY_TRACING_MASK_STATIC_OCCLUDERS 0x02u
#define RAY_TRACING_MASK_DYNAMIC_OCCLUDERS 0x04u
#define RAY_TRACING_MASK_OCCLUDERS 0x06u
#define RAY_TRACING_MASK_TRANSPORT 0x08u

StructuredBuffer<RayTracingInstanceRecord> SRV_RayTracingInstances;

// True when a light with this culling mask and caster layers takes the instance as a caster.
bool RayTracingInstancePassesCasterFilter(RayTracingInstanceRecord record, uint cullingMask, uint casterLayers)
{
    return (cullingMask & (1u << record.layer)) != 0 && (record.renderingLayerMask & casterLayers) != 0;
}

#endif
