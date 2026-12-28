using System.Runtime.InteropServices;
using InfinityTech.Rendering.GlobalIllumination;
using InfinityTech.Rendering.MeshPipeline;

namespace InfinityTech.Rendering.Pipeline
{
    /// <summary>
    /// What a ray hit, by the hit's instance ID: the UnifiedRayTracing instance ID of every instance is its slot in the ray
    /// tracing environment's instance table, so a kernel reads the owner's caster filters, global illumination owner, the hit
    /// section's triangles in the geometry table (<see cref="RayTracingGeometryTable"/>) and the section material's constants
    /// (<see cref="RayTracingMaterialConstants"/>) without the backend's own instance list. Membership of the global
    /// illumination sets is the instance mask: the occluders of light visibility (geometry that affects indirect lighting and
    /// casts shadows; the static ones are what a bake cooks, the others only runtime producers see) and the transport geometry
    /// (geometry that affects indirect lighting).
    /// </summary>
    // GPU-RECORD: RayTracingInstanceRecord Shaders/Library/RayTracing/RayTracingInstances.hlsl
    [StructLayout(LayoutKind.Sequential)]
    internal struct RayTracingInstanceRecord
    {
        // The owner's GameObject layer, 0-31 (a light's culling mask filters it).
        public uint layer;
        // The owner's rendering layers (a light's caster layers filter them).
        public uint renderingLayerMask;
        // The renderer and submesh the instance draws (SurfelOwner), which the surfels a bake placed on it name too.
        public uint surfelOwner;
        // CookedGeometryFlag, TwoSidedFlag.
        public uint flags;
        // The section's first position in the geometry table's position pool; its triangle indices are relative to it.
        // NoGeometry when the section has no geometry.
        public uint geometryVertexBase;
        // The first index of the section's triangle list in the geometry table's index pool (three per triangle, in primitive
        // index order). NoGeometry when the section has no geometry.
        public uint geometryIndexBase;
        // RayTracingMaterialConstants.albedo: linear diffuse reflectance as RGBA8 UNorm.
        public uint albedo;
        // RayTracingMaterialConstants.emissionRG and emissionB: linear emission as half floats.
        public uint emissionRG;
        public uint emissionB;

        public const uint NoGeometry = 0xFFFFFFFFu;
        // The instance's geometry is what a global illumination bake cooks as transport geometry
        // (GlobalIlluminationSceneExtraction): a static mesh entity flagged AffectIndirect, or a native renderer that is a static
        // shadow caster and casts shadows.
        public const uint CookedGeometryFlag = 0x01u;
        // The section's material draws both sides (RayTracingMaterialConstants.twoSided): a hit on either is a front hit.
        public const uint TwoSidedFlag = 0x02u;
        // Instance masks: every instance, the static and the dynamic global illumination occluders (visibility rays trace
        // both) and the transport geometry.
        public const uint AllInstancesMask = 0x01u;
        public const uint StaticOccluderMask = 0x02u;
        public const uint DynamicOccluderMask = 0x04u;
        public const uint TransportMask = 0x08u;

        /// <summary>The owner's record, before its section's geometry and material are known.</summary>
        public static RayTracingInstanceRecord Create(int layer, uint renderingLayerMask, bool cookedGeometry)
        {
            return new RayTracingInstanceRecord
            {
                layer = (uint)layer & 31u,
                renderingLayerMask = renderingLayerMask,
                surfelOwner = SurfelOwner.None,
                flags = cookedGeometry ? CookedGeometryFlag : 0u,
                geometryVertexBase = NoGeometry,
                geometryIndexBase = NoGeometry,
            };
        }

        /// <summary>One section's record: the owner's record with the section's surfel owner, geometry ranges and material constants.</summary>
        public RayTracingInstanceRecord WithSection(uint surfelOwner, uint vertexBase, uint indexBase, in RayTracingMaterialConstants material)
        {
            RayTracingInstanceRecord record = this;
            record.surfelOwner = surfelOwner;
            record.geometryVertexBase = vertexBase;
            record.geometryIndexBase = indexBase;
            record.albedo = material.albedo;
            record.emissionRG = material.emissionRG;
            record.emissionB = material.emissionB;
            record.flags |= material.twoSided ? TwoSidedFlag : 0u;
            return record;
        }

        public static uint InstanceMask(bool transport, bool occluder, bool dynamic)
            => AllInstancesMask | (transport ? TransportMask : 0u) | (occluder ? (dynamic ? DynamicOccluderMask : StaticOccluderMask) : 0u);

        /// <summary>A mesh entity's mask: it affects indirect lighting (transport), and occludes when it also casts shadows.</summary>
        public static uint InstanceMask(EMeshEntityFlags flags, bool dynamic)
        {
            bool indirect = (flags & EMeshEntityFlags.AffectIndirect) != 0;
            return InstanceMask(indirect, indirect && (flags & EMeshEntityFlags.CastShadow) != 0, dynamic);
        }

        /// <summary>A mesh entity is cooked geometry when it is static and affects indirect lighting.</summary>
        public static bool IsCookedGeometry(EMeshEntityFlags flags, bool dynamic) => !dynamic && (flags & EMeshEntityFlags.AffectIndirect) != 0;

        /// <summary>
        /// A transport ray reads both records alike: emissive or not, and with one front face or two. Which surfel a gather source
        /// names, and with which part of its direction, depends on nothing else of the material.
        /// </summary>
        public bool ReadsAsSourceLike(in RayTracingInstanceRecord other)
            => (emissionRG | emissionB) != 0u == ((other.emissionRG | other.emissionB) != 0u) && ((flags ^ other.flags) & TwoSidedFlag) == 0;

        /// <summary>The two records' sections carry the same material constants.</summary>
        public bool HasMaterialOf(in RayTracingInstanceRecord other)
            => albedo == other.albedo && emissionRG == other.emissionRG && emissionB == other.emissionB && ((flags ^ other.flags) & TwoSidedFlag) == 0;

        public bool Equals(in RayTracingInstanceRecord other)
            => layer == other.layer && renderingLayerMask == other.renderingLayerMask && surfelOwner == other.surfelOwner && flags == other.flags
            && geometryVertexBase == other.geometryVertexBase && geometryIndexBase == other.geometryIndexBase && HasMaterialOf(other);
    }
}
