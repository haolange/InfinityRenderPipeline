using Unity.Mathematics;
using UnityEngine;
using InfinityTech.Component;

namespace InfinityTech.Rendering.Reflection
{
    // Where an atlas cube influences the world: an oriented box of half extents, or a sphere, with a fade band inside it.
    internal struct ReflectionInfluence
    {
        public Vector3 center;
        public Quaternion rotation;
        public Vector3 extents;
        public bool sphere;
        public float radius;
        public float blendDistance;
        // Positive for a box bounded by axial rays. A ray reaching this limit has no known surface.
        public float boundaryRayLimit;

        public static ReflectionInfluence CreateRoomBox(Bounds room, float rayLimit)
        {
            Vector3 halfSize = room.extents;
            float shortest = Mathf.Min(halfSize.x, Mathf.Min(halfSize.y, halfSize.z));
            return new ReflectionInfluence
            {
                center = room.center,
                rotation = Quaternion.identity,
                extents = halfSize,
                blendDistance = Mathf.Min(1.0f, 0.25f * shortest),
                boundaryRayLimit = rayLimit,
            };
        }
    }

    // How a reflection ray is corrected before it samples the cube: the proxy it is intersected with and the point the
    // cube was captured from. Auto projects onto the influence shape when autoProjects is set (a probe's Box Projection;
    // always for a raster reflection volume).
    internal struct ReflectionProjection
    {
        public EReflectionProjectionProxy proxy;
        public bool autoProjects;
        public Vector3 boxExtents;
        public float sphereRadius;
        public Vector3 captureWS;
    }

    // The one builder of ReflectionProbeRecord (Shaders/Library/Lighting/ReflectionProjection.hlsl), shared by the
    // clustered probes (ReflectionContext) and the raster reflection volumes (ProbeModule).
    internal static class ReflectionRecordPack
    {
        // firstSlice < 0 marks a cube without an atlas slot, which shaders skip.
        public static ReflectionProbeRecord Build(in ReflectionInfluence influence, in ReflectionProjection projection, float intensity,
            int firstSlice, int mipCount, float fadeOut)
        {
            // Orthonormal world-to-box 3x4 affine rows.
            Matrix4x4 rotation = Matrix4x4.Rotate(Quaternion.Inverse(influence.rotation));
            var row0 = new Vector3(rotation.m00, rotation.m01, rotation.m02);
            var row1 = new Vector3(rotation.m10, rotation.m11, rotation.m12);
            var row2 = new Vector3(rotation.m20, rotation.m21, rotation.m22);
            var worldToBox0 = new Vector4(row0.x, row0.y, row0.z, -Vector3.Dot(row0, influence.center));
            var worldToBox1 = new Vector4(row1.x, row1.y, row1.z, -Vector3.Dot(row1, influence.center));
            var worldToBox2 = new Vector4(row2.x, row2.y, row2.z, -Vector3.Dot(row2, influence.center));

            float largestExtent = math.cmax(new float3(influence.extents.x, influence.extents.y, influence.extents.z));
            float mode;
            Vector4 proxy;
            switch (projection.proxy)
            {
                case EReflectionProjectionProxy.None:
                    mode = 0.0f;
                    proxy = new Vector4(0.0f, 0.0f, 0.0f, fadeOut);
                    break;
                case EReflectionProjectionProxy.Box:
                {
                    mode = 1.0f;
                    Vector3 extents = Vector3.Max(projection.boxExtents, new Vector3(1e-3f, 1e-3f, 1e-3f));
                    proxy = new Vector4(extents.x, extents.y, extents.z, fadeOut);
                    break;
                }
                case EReflectionProjectionProxy.Sphere:
                {
                    mode = 2.0f;
                    float radius = projection.sphereRadius > 0.0f ? projection.sphereRadius : (influence.sphere ? influence.radius : largestExtent);
                    proxy = new Vector4(radius, 0.0f, 0.0f, fadeOut);
                    break;
                }
                default:
                    mode = projection.autoProjects ? (influence.sphere ? 2.0f : 1.0f) : 0.0f;
                    proxy = influence.sphere
                        ? new Vector4(influence.radius, 0.0f, 0.0f, fadeOut)
                        : new Vector4(influence.extents.x, influence.extents.y, influence.extents.z, fadeOut);
                    break;
            }

            var capture = new Vector4(projection.captureWS.x, projection.captureWS.y, projection.captureWS.z, 1.0f);
            float blend = influence.blendDistance;
            return new ReflectionProbeRecord
            {
                worldToBox0 = worldToBox0,
                worldToBox1 = worldToBox1,
                worldToBox2 = worldToBox2,
                extents = influence.sphere
                    ? new Vector4(influence.radius + blend, 0.0f, 0.0f, blend)
                    : new Vector4(influence.extents.x + blend, influence.extents.y + blend, influence.extents.z + blend, blend),
                capture = new Vector4(Vector4.Dot(worldToBox0, capture), Vector4.Dot(worldToBox1, capture), Vector4.Dot(worldToBox2, capture), mode),
                projection = proxy,
                parameters = new Vector4(intensity, firstSlice, mipCount - 1, influence.sphere ? 1.0f : -influence.boundaryRayLimit),
            };
        }
    }
}
