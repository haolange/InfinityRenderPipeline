using Unity.Mathematics;
using UnityEngine;
using InfinityTech.Rendering.RenderGraph;

namespace InfinityTech.Rendering.MeshPipeline
{
    /// <summary>
    /// A Hi-Z occluder: the furthest-depth pyramid (mip 0 is half the full extent), the view-projection it was built with and
    /// the full-resolution extent. A history occluder is the previous frame's pyramid and proves occlusion only for entities
    /// whose transform did not change since. <see cref="None"/> tests the frustum only.
    /// </summary>
    internal readonly struct MeshOccluder
    {
        internal readonly RGTextureHandle furthestHandle;
        internal readonly Matrix4x4 viewProjection;
        internal readonly int2 extent;
        internal readonly int mipCount;
        internal readonly bool history;

        internal MeshOccluder(RGTextureHandle furthestHandle, Matrix4x4 viewProjection, int2 extent, int mipCount, bool history)
        {
            this.furthestHandle = furthestHandle;
            this.viewProjection = viewProjection;
            this.extent = extent;
            this.mipCount = mipCount;
            this.history = history;
        }

        internal static MeshOccluder None => default;

        internal bool isValid => furthestHandle.IsValid();
    }

    /// <summary>
    /// What a view batch evaluates on the CPU once per entity: the culling context, mesh motion, and resolved backend policy.
    /// <see cref="MeshGraphRecording.CullMeshViews"/> turns a span of descriptors into <see cref="RGMeshViewHandle"/>s;
    /// <see cref="MeshGraphRecording.CullMeshViewOccluded"/> optionally refines a handle against a Hi-Z <see cref="MeshOccluder"/>.
    /// </summary>
    internal readonly struct MeshViewDesc
    {
        internal readonly MeshCullingContext cullingContext;
        internal readonly MeshMotionBinding motion;
        internal readonly EMeshDrawBackendPolicy requestedBackend;

        internal MeshViewDesc(in MeshCullingContext cullingContext, in MeshMotionBinding motion,
            EMeshDrawBackendPolicy requestedBackend = EMeshDrawBackendPolicy.Auto)
        {
            this.cullingContext = cullingContext;
            this.motion = motion;
            this.requestedBackend = requestedBackend;
        }
    }
}
