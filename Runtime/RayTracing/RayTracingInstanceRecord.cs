using System.Runtime.InteropServices;
using InfinityTech.Rendering.MeshPipeline;

namespace InfinityTech.Rendering.Pipeline
{
    /// <summary>
    /// What a ray hit, by the hit's instance ID: the UnifiedRayTracing instance ID of every instance is its slot in the ray
    /// tracing environment's instance table, so a kernel reads the owner's caster filters and global illumination owner
    /// without the backend's own instance list. Membership of the global illumination sets is the instance mask: the
    /// occluders of light visibility (geometry that affects indirect lighting and casts shadows; the static ones are what a
    /// bake cooks, the others only runtime producers see) and the transport geometry (geometry that affects indirect lighting).
    /// </summary>
    // GPU-RECORD: RayTracingInstanceRecord Shaders/Library/RayTracing/RayTracingInstances.hlsl
    [StructLayout(LayoutKind.Sequential)]
    internal struct RayTracingInstanceRecord
    {
        // The owner's GameObject layer, 0-31 (a light's culling mask filters it).
        public uint layer;
        // The owner's rendering layers (a light's caster layers filter them).
        public uint renderingLayerMask;
        // The owner index of this instance's surfels in the global illumination data; NoSurfelOwner when it has none.
        public uint surfelOwner;

        public const uint NoSurfelOwner = 0xFFFFFFFFu;
        // Instance masks: every instance, the static and the dynamic global illumination occluders (visibility rays trace
        // both) and the transport geometry.
        public const uint AllInstancesMask = 0x01u;
        public const uint StaticOccluderMask = 0x02u;
        public const uint DynamicOccluderMask = 0x04u;
        public const uint TransportMask = 0x08u;

        public static RayTracingInstanceRecord Create(int layer, uint renderingLayerMask)
        {
            return new RayTracingInstanceRecord { layer = (uint)layer & 31u, renderingLayerMask = renderingLayerMask, surfelOwner = NoSurfelOwner };
        }

        public static uint InstanceMask(bool transport, bool occluder, bool dynamic)
            => AllInstancesMask | (transport ? TransportMask : 0u) | (occluder ? (dynamic ? DynamicOccluderMask : StaticOccluderMask) : 0u);

        /// <summary>A mesh entity's mask: it affects indirect lighting (transport), and occludes when it also casts shadows.</summary>
        public static uint InstanceMask(EMeshEntityFlags flags, bool dynamic)
        {
            bool indirect = (flags & EMeshEntityFlags.AffectIndirect) != 0;
            return InstanceMask(indirect, indirect && (flags & EMeshEntityFlags.CastShadow) != 0, dynamic);
        }

        public bool Equals(in RayTracingInstanceRecord other)
            => layer == other.layer && renderingLayerMask == other.renderingLayerMask && surfelOwner == other.surfelOwner;
    }
}
