using Unity.Mathematics;
using InfinityTech.Core.Geometry;

namespace InfinityTech.Rendering.MeshPipeline
{
    /// <summary>
    /// Single CPU culling authority for one entity under a culling context (eligibility, LOD selection and frustum planes).
    /// </summary>
    internal static class MeshCulling
    {
        public static bool Eligible(in MeshEntityDesc desc, in MeshCullingContext context)
        {
            return (desc.flags & EMeshEntityFlags.Visible) != 0
                && (unchecked((uint)desc.layerMask) & context.layerMask) != 0
                && (desc.sceneCullingMask & context.sceneCullingMask) != 0
                && (context.filterRenderingLayers == 0 || (desc.renderingLayerMask & context.renderingLayerMask) != 0);
        }

        public static bool OutsidePlanes(in MeshCullingContext context, in BoundingBox bound)
        {
            for (int i = 0; i < (int)context.planeCount; ++i)
            {
                float4 plane = context.GetPlane(i);
                float radius = math.dot(math.abs(plane.xyz), bound.extents);
                if (math.dot(plane.xyz, bound.center) + plane.w + radius < 0)
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Classifies an axis-aligned box against the culling planes: +1 when strictly inside every plane,
        /// -1 when strictly outside at least one plane, and 0 when intersecting the frustum.
        /// </summary>
        public static int ClassifyPlanes(in MeshCullingContext context, in BoundingBox bound)
        {
            bool allInside = true;
            for (int i = 0; i < (int)context.planeCount; ++i)
            {
                float4 plane = context.GetPlane(i);
                float dist = math.dot(plane.xyz, bound.center) + plane.w;
                float radius = math.dot(math.abs(plane.xyz), bound.extents);
                float eps = math.max(1e-4f, (math.abs(dist) + radius) * 1e-5f);
                if (dist + radius < -eps)
                {
                    return -1;
                }
                if (!(dist - radius > eps))
                {
                    allInside = false;
                }
            }
            return allInside ? 1 : 0;
        }

        /// <summary>The packed visibility word of one entity: eligibility, then the LOD selection, then the frustum.</summary>
        public static uint Evaluate(in MeshEntity entity, in MeshLODChain lod, in BoundingBox bound, in MeshCullingContext context, in MeshLODProjection projection)
        {
            if (entity.elementSetIndex < 0 || !Eligible(entity.desc, context))
            {
                return 0u;
            }
            MeshLODSelection.Select(lod, bound, projection, out byte level, out float fade);
            uint packed = MeshLODSelection.Pack(level, fade);
            return packed != 0u && OutsidePlanes(context, bound) ? 0u : packed;
        }
    }
}
