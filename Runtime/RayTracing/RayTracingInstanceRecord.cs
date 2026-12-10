using System.Runtime.InteropServices;

namespace InfinityTech.Rendering.Pipeline
{
    /// <summary>
    /// What a ray hit, by the hit's instance ID: the UnifiedRayTracing instance ID of every instance is its slot in the ray
    /// tracing environment's instance table, so a kernel reads the owner's caster filters and global illumination owner
    /// without the backend's own instance list. Membership of the global illumination caster set is the instance mask.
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
        // Instance masks: every instance, and the global illumination caster set (static geometry that affects indirect
        // lighting) traced by visibility and transport rays.
        public const uint AllInstancesMask = 0x01u;
        public const uint CasterMask = 0x02u;

        public static RayTracingInstanceRecord Create(int layer, uint renderingLayerMask)
        {
            return new RayTracingInstanceRecord { layer = (uint)layer & 31u, renderingLayerMask = renderingLayerMask, surfelOwner = NoSurfelOwner };
        }

        public static uint InstanceMask(bool caster) => caster ? AllInstancesMask | CasterMask : AllInstancesMask;

        public bool Equals(in RayTracingInstanceRecord other)
            => layer == other.layer && renderingLayerMask == other.renderingLayerMask && surfelOwner == other.surfelOwner;
    }
}
