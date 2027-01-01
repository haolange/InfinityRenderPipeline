using System.Collections.Generic;
using Unity.Profiling;
using UnityEngine.Rendering;

namespace InfinityTech.Rendering.MeshPipeline
{
    // One owner for Mesh pass samplers and draw marker names. Shader LightModes are separate contracts.
    internal static class MeshDrawProfiling
    {
        private static readonly ProfilingSampler s_ViewProduction = new ProfilingSampler("ComputeMeshView");
        private static readonly ProfilingSampler s_ViewUpload = new ProfilingSampler("UploadMeshView");
        private static readonly ProfilingSampler s_Production = new ProfilingSampler("ComputeMeshDrawList");
        private static readonly ProfilingSampler s_Upload = new ProfilingSampler("UploadMeshData");
        private static readonly ProfilingSampler s_TransformUpload = new ProfilingSampler("UploadMeshTransformChanges");
        private static readonly ProfilingSampler s_TransformBuild = new ProfilingSampler("ComputeMeshTransformVersion");
        private static readonly ProfilingSampler[] s_Passes = { s_ViewProduction, s_ViewUpload, s_Production, s_Upload, s_TransformUpload, s_TransformBuild };

        // Only graph passes contribute to the timing sum.
        internal static IReadOnlyList<ProfilingSampler> passes => s_Passes;
        internal static ProfilingSampler viewProduction => s_ViewProduction;
        internal static ProfilingSampler viewUpload => s_ViewUpload;
        internal static ProfilingSampler production => s_Production;
        internal static ProfilingSampler upload => s_Upload;
        internal static ProfilingSampler transformUpload => s_TransformUpload;
        internal static ProfilingSampler transformBuild => s_TransformBuild;

        internal static readonly ProfilerMarker cpuCleanup = new ProfilerMarker("MeshCPU.CleanupComplete");
        internal static readonly ProfilingSampler viewOcclusion = new ProfilingSampler("Occlusion");
        internal static readonly ProfilingSampler writeDrawList = new ProfilingSampler("WriteDrawList");

        private static readonly ProfilingSampler s_ShadowDrawDirect = new ProfilingSampler("Shadows.DrawMeshDirect");
        private static readonly ProfilingSampler s_ShadowDrawIndirect = new ProfilingSampler("Shadows.DrawMeshIndirect");
        private static readonly ProfilingSampler s_RenderLoopDrawDirect = new ProfilingSampler("RenderLoop.DrawMeshDirect");
        private static readonly ProfilingSampler s_RenderLoopDrawIndirect = new ProfilingSampler("RenderLoop.DrawMeshIndirect");

        private static readonly List<ProfilingSampler> s_Slices = new List<ProfilingSampler>(8);

        internal static ProfilingSampler SliceSampler(int index)
        {
            if (index < 0)
                throw new System.ArgumentOutOfRangeException(nameof(index), index, "Slice marker index is out of range.");
            while (s_Slices.Count <= index)
            {
                s_Slices.Add(null);
            }
            return s_Slices[index] ?? (s_Slices[index] = new ProfilingSampler("Slice" + index));
        }

        // A pass cache resolves its sampler and CPU markers once, named by its pass token.
        internal static ProfilingSampler PassSampler(in MeshPassDesc desc) => new ProfilingSampler(desc.token);
        internal static ProfilerMarker CpuMarker(string stage, in MeshPassDesc desc) => new ProfilerMarker("MeshCPU." + stage + "." + desc.token);

        /// <summary>Draws of a pass whose members cast shadows sit under <c>Shadows.*</c>, every other pass under <c>RenderLoop.*</c>.</summary>
        internal static ProfilingSampler DrawSampler(in MeshPassDesc desc, bool indirect)
            => (desc.requireEntityFlags & EMeshEntityFlags.CastShadow) != 0
                ? (indirect ? s_ShadowDrawIndirect : s_ShadowDrawDirect)
                : (indirect ? s_RenderLoopDrawIndirect : s_RenderLoopDrawDirect);
    }
}
