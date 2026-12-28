#ifndef INFINITY_RAY_TRACING_INSTANCES_INCLUDED
#define INFINITY_RAY_TRACING_INSTANCES_INCLUDED

// The ray tracing environment's instance table, indexed by a hit's instance ID (RayTracingInstanceRecord.cs).
// geometryVertexBase and geometryIndexBase locate the hit section in the geometry table (RayTracingGeometry.hlsl),
// RAY_TRACING_NO_GEOMETRY when it has none. albedo is linear diffuse reflectance as RGBA8 UNorm (red in bits 0-7); emissionRG
// and emissionB are linear emission as half floats (red in the low and green in the high half of emissionRG, blue in the low
// half of emissionB).
struct RayTracingInstanceRecord
{
    uint layer;
    uint renderingLayerMask;
    uint surfelOwner;
    uint flags;
    uint geometryVertexBase;
    uint geometryIndexBase;
    uint albedo;
    uint emissionRG;
    uint emissionB;
};

// surfelOwner: the renderer and submesh the instance draws, as global illumination surfels name theirs (SurfelOwner, 24 bits).
#define RAY_TRACING_NO_SURFEL_OWNER 0xFFFFFFu
#define RAY_TRACING_NO_GEOMETRY 0xFFFFFFFFu
// flags: the instance's geometry is what a global illumination bake cooks as transport geometry.
#define RAY_TRACING_INSTANCE_COOKED_GEOMETRY 0x01u
// flags: the section's material draws both sides.
#define RAY_TRACING_INSTANCE_TWO_SIDED 0x02u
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
