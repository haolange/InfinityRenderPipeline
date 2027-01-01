// Reflection projection

#ifndef INFINITY_REFLECTION_PROJECTION_INCLUDED
#define INFINITY_REFLECTION_PROJECTION_INCLUDED

#include "../Common.hlsl"
#include "../AtmosphereCommon.hlsl"
#include "../Spatial/SpatialGeometry.hlsl"

// One prefiltered cube of the reflection probe atlas placed in the world: a clustered reflection probe or a raster
// reflection volume. Both evaluate the same influence fade and parallax projection and sample the atlas with the same
// roughness-to-mip mapping (mip m = roughness m / (mipCount - 1)).

// C# ReflectionProbeRecord (Runtime/Reflection/ReflectionContext.cs, GPU-RECORD marker).
struct ReflectionProbeRecord
{
    // World to influence-box space (rows of a 3x4 affine; centered at origin).
    float4 worldToBox0;
    float4 worldToBox1;
    float4 worldToBox2;
    // xyz = influence half extents (box, including the blend band) or radius in x (sphere); w = blend distance.
    float4 extents;
    // xyz = capture position in box space (projection origin); w = projection proxy: 0 none, 1 box, 2 sphere.
    float4 capture;
    // xyz = projection box half extents or sphere radius in x; w = distance fade-out [0..1), 0 = full visibility.
    float4 projection;
    // x = intensity (HDR decode included); y = first atlas slice, negative when the cube has no slot; z = atlas mip
    // count - 1; w = 1 sphere, 0 box, negative axial ray limit for a bounded box.
    float4 parameters;
};

float3 ReflectionBoxPosition(ReflectionProbeRecord record, float3 positionWS)
{
    float4 p = float4(positionWS, 1.0);
    return float3(dot(record.worldToBox0, p), dot(record.worldToBox1, p), dot(record.worldToBox2, p));
}

float3 ReflectionBoxDirection(ReflectionProbeRecord record, float3 directionWS)
{
    return float3(dot(record.worldToBox0.xyz, directionWS), dot(record.worldToBox1.xyz, directionWS), dot(record.worldToBox2.xyz, directionWS));
}

// Preserve the inside fade at open ends and along tangent surfaces. Only the receiving side of a hit
// face can use the outer band. Test the original point before applying any normal-dependent offset.
float ReflectionRoomWeight(ReflectionProbeRecord record, float3 boxPosition, float3 normalWS)
{
    float blend = record.extents.w;
    float3 room = record.extents.xyz - blend;
    float3 clearance = room - abs(boxPosition);
    const float reconstructionTolerance = 1e-4;
    float3 normal = ReflectionBoxDirection(record, normalWS);
    bool facing = dot(record.capture.xyz - boxPosition, normal) > 0;
    float closest = min(clearance.x, min(clearance.y, clearance.z));
    if (facing ? closest < -reconstructionTolerance : closest <= reconstructionTolerance)
        return 0;

    float3 side = sign(boxPosition);
    float3 reach = room - side * record.capture.xyz;
    float3 inward = facing ? saturate(-side * normal) : 0;
    float3 contact = reach < -record.parameters.w - reconstructionTolerance ? inward : 0;

    float3 distanceToEdge = clearance + contact * blend;
    return saturate(min(distanceToEdge.x, min(distanceToEdge.y, distanceToEdge.z)) / max(blend, 1e-4));
}

float ReflectionVolumeWeight(ReflectionProbeRecord record, float3 boxPosition)
{
    if (record.parameters.w > 0)
    {
        return SpatialSphereInfluenceWeight(boxPosition, record.extents.x, record.extents.w);
    }
    return SpatialBoxInfluenceWeight(boxPosition, record.extents.xyz, record.extents.w);
}

float ReflectionInfluenceWeight(ReflectionProbeRecord record, float3 boxPosition, float3 normalWS)
{
    if (record.parameters.w < 0)
        return ReflectionRoomWeight(record, boxPosition, normalWS);
    return ReflectionVolumeWeight(record, boxPosition);
}

// The box-space direction the cube is sampled in: the reflection ray intersected with the projection proxy and seen
// from the capture position (parallax correction), or the ray itself without a proxy.
float3 ReflectionProjectDirection(ReflectionProbeRecord record, float3 boxPosition, float3 boxDirection)
{
    float3 direction = boxDirection;
    if (record.capture.w > 1.5)
    {
        float t = SpatialRayIntersectSphere(boxPosition, boxDirection, record.projection.x);
        direction = boxPosition + boxDirection * t - record.capture.xyz;
    }
    else if (record.capture.w > 0.5)
    {
        float t = SpatialRayIntersectBox(boxPosition, boxDirection, record.projection.xyz);
        direction = boxPosition + boxDirection * t - record.capture.xyz;
    }
    return direction;
}

float3 ReflectionWorldDirection(ReflectionProbeRecord record, float3 directionBox)
{
    return mul(directionBox, float3x3(record.worldToBox0.xyz, record.worldToBox1.xyz, record.worldToBox2.xyz));
}

float ReflectionReference(float4 moments, float3 direction)
{
    return max(dot(moments, float4(1, 3 * direction)), moments.x * 0.05);
}

// Limit gain near a zero crossing of the truncated L1 without lifting black receivers.
float ReflectionNormalization(float4 moments, float3 sampleDirection, float localLuminance)
{
    float reference = ReflectionReference(moments, sampleDirection);
    return min(2.0, localLuminance / max(reference, 1e-12));
}

// The record's prefiltered cube at a box-space direction and perceptual roughness.
float3 SampleReflectionAtlas(Texture2DArray<float4> atlas, ReflectionProbeRecord record, float3 directionBox, float perceptualRoughness)
{
    float3 directionWS = ReflectionWorldDirection(record, directionBox);
    return SampleCubemapArraySeamless(atlas, (uint)record.parameters.y, directionWS, saturate(perceptualRoughness) * record.parameters.z)
        * record.parameters.x;
}

#endif
