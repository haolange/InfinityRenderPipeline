#ifndef INFINITY_RAY_TRACING_GEOMETRY_INCLUDED
#define INFINITY_RAY_TRACING_GEOMETRY_INCLUDED

// The ray tracing environment's geometry table and instance transforms (RayTracingGeometryTable.cs,
// RayTracingInstanceTransform.cs), registered with the instance table by the frame-scope ray tracing scene pass: a hit's
// instance ID and primitive index give its triangle in world space, and its instance ID the section material's constants.

#include "RayTracingInstances.hlsl"

// One instance's object-to-world transform: the first three rows of its localToWorld matrix.
struct RayTracingInstanceTransform
{
    float4 row0;
    float4 row1;
    float4 row2;
};

// Object-space positions; a section's mesh vertices start at its record's geometryVertexBase.
StructuredBuffer<float3> SRV_RayTracingPositions;
// Triangle lists, three indices per triangle in primitive index order, relative to the record's geometryVertexBase; a
// section's list starts at its record's geometryIndexBase.
StructuredBuffer<uint> SRV_RayTracingIndices;
// By instance ID.
StructuredBuffer<RayTracingInstanceTransform> SRV_RayTracingInstanceTransforms;

float3 RayTracingTransformPoint(RayTracingInstanceTransform transform, float3 position)
{
    return float3(dot(transform.row0.xyz, position) + transform.row0.w,
                  dot(transform.row1.xyz, position) + transform.row1.w,
                  dot(transform.row2.xyz, position) + transform.row2.w);
}

// The world-space vertices of a hit's triangle in the mesh's index order, so a hit's uvBarycentrics weight p1 and p2; false
// when the hit instance has no geometry.
bool TryFetchHitTriangleWS(uint instanceID, uint primitiveIndex, out float3 p0, out float3 p1, out float3 p2)
{
    RayTracingInstanceRecord record = SRV_RayTracingInstances[instanceID];
    if (record.geometryVertexBase == RAY_TRACING_NO_GEOMETRY)
    {
        p0 = 0.0;
        p1 = 0.0;
        p2 = 0.0;
        return false;
    }
    uint first = record.geometryIndexBase + primitiveIndex * 3u;
    uint3 indices = uint3(SRV_RayTracingIndices[first], SRV_RayTracingIndices[first + 1u], SRV_RayTracingIndices[first + 2u]) + record.geometryVertexBase;
    RayTracingInstanceTransform transform = SRV_RayTracingInstanceTransforms[instanceID];
    p0 = RayTracingTransformPoint(transform, SRV_RayTracingPositions[indices.x]);
    p1 = RayTracingTransformPoint(transform, SRV_RayTracingPositions[indices.y]);
    p2 = RayTracingTransformPoint(transform, SRV_RayTracingPositions[indices.z]);
    return true;
}

// The unit geometric normal of a hit's triangle on the side the backend reports as front: toward the ray origin for a
// front-face hit, away from it for a back-face hit. Facing is the backend's: the compute backend decides it in object space,
// front when dot(cross(rayDirection, v2 - v0), v1 - v0) is positive (Unity's clockwise winding), so a mirrored instance
// transform keeps the authored front face while it reverses the world-space winding of p0, p1, p2. The side therefore follows
// isFrontFace, never the winding.
float3 HitGeometricNormalWS(float3 p0, float3 p1, float3 p2, bool isFrontFace, float3 rayDirection)
{
    float3 normal = normalize(cross(p1 - p0, p2 - p0));
    normal = dot(normal, rayDirection) > 0.0 ? -normal : normal;
    return isFrontFace ? normal : -normal;
}

// Linear diffuse reflectance of the hit section's material: base color times one minus metallic.
float3 InstanceAlbedo(uint instanceID)
{
    uint albedo = SRV_RayTracingInstances[instanceID].albedo;
    return float3(uint3(albedo, albedo >> 8, albedo >> 16) & 0xFFu) / 255.0;
}

// Linear emission of the hit section's material.
float3 InstanceEmission(uint instanceID)
{
    RayTracingInstanceRecord record = SRV_RayTracingInstances[instanceID];
    return float3(f16tof32(record.emissionRG), f16tof32(record.emissionRG >> 16), f16tof32(record.emissionB));
}

// The renderer and submesh of the hit instance, as the surfels on it name it; RAY_TRACING_NO_SURFEL_OWNER when unknown.
uint InstanceSurfelOwner(uint instanceID) { return SRV_RayTracingInstances[instanceID].surfelOwner; }

// True when the hit instance's geometry is what a global illumination bake cooks as transport geometry.
bool InstanceIsCookedGeometry(uint instanceID)
{
    return (SRV_RayTracingInstances[instanceID].flags & RAY_TRACING_INSTANCE_COOKED_GEOMETRY) != 0;
}

// True when the hit section's material draws both sides: a hit on its back is a front hit of its other side.
bool InstanceIsTwoSided(uint instanceID)
{
    return (SRV_RayTracingInstances[instanceID].flags & RAY_TRACING_INSTANCE_TWO_SIDED) != 0;
}

#endif
