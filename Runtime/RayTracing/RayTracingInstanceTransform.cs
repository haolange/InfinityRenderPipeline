using System.Runtime.InteropServices;
using Unity.Mathematics;
using UnityEngine;

namespace InfinityTech.Rendering.Pipeline
{
    /// <summary>
    /// One instance's object-to-world transform by instance slot: the first three rows of its localToWorld matrix (each row
    /// is (m_r0, m_r1, m_r2, m_r3)), the pose the acceleration structure holds for the instance.
    /// </summary>
    // GPU-RECORD: RayTracingInstanceTransform Shaders/Library/RayTracing/RayTracingGeometry.hlsl
    [StructLayout(LayoutKind.Sequential)]
    internal struct RayTracingInstanceTransform
    {
        public float4 row0;
        public float4 row1;
        public float4 row2;

        public static RayTracingInstanceTransform FromMatrix(in Matrix4x4 localToWorld)
        {
            return new RayTracingInstanceTransform
            {
                row0 = new float4(localToWorld.m00, localToWorld.m01, localToWorld.m02, localToWorld.m03),
                row1 = new float4(localToWorld.m10, localToWorld.m11, localToWorld.m12, localToWorld.m13),
                row2 = new float4(localToWorld.m20, localToWorld.m21, localToWorld.m22, localToWorld.m23),
            };
        }
    }
}
