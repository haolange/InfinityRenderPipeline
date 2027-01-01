using System;
using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;
using InfinityTech.Rendering.RenderGraph;
using InfinityTech.Rendering.GPUResource;

namespace InfinityTech.Rendering.MeshPipeline
{
    /// <summary>
    /// CPU direct drawing: a draw list's instance-to-entity and optional fade tables are uploaded once, then every non-empty
    /// run is one <c>DrawMeshInstancedProcedural</c>. The property block's buffers are set once per draw list.
    /// </summary>
    internal sealed class MeshDrawCPUBackend : IDisposable
    {
        private static readonly GlobalKeyword s_LodDither = GlobalKeyword.Create("INFINITY_LOD_DITHER");
        private readonly ResourcePool m_Pool;
        private readonly MaterialPropertyBlock m_Properties = new MaterialPropertyBlock();
        private readonly List<BufferHandle> m_Retired = new List<BufferHandle>(16);

        internal MeshDrawCPUBackend(ResourcePool pool) => m_Pool = pool;

        /// <summary>Record-time allocation sized by deduplicated pass worst-case instance and fading counts.</summary>
        internal void AllocateInstances(int maxInstanceCount, int maxFadingInstanceCount, out BufferHandle instancesHandle, out BufferHandle fadesHandle)
        {
            instancesHandle = m_Pool.GetBuffer(new BufferDescriptor(math.max(16, maxInstanceCount), sizeof(uint)) { name = "MeshInstanceToEntity" });
            if (maxFadingInstanceCount <= 0)
            {
                fadesHandle = default;
                return;
            }
            try
            {
                fadesHandle = m_Pool.GetBuffer(new BufferDescriptor(math.max(16, maxFadingInstanceCount), sizeof(float)) { name = "MeshInstanceFade" });
            }
            catch
            {
                m_Pool.ReleaseBuffer(instancesHandle);
                instancesHandle = default;
                throw;
            }
        }

        internal void Upload(CommandBuffer commands, MeshPassCache cache, ref MeshDrawListBuild build, in BufferHandle instancesHandle, in BufferHandle fadesHandle)
        {
            using (cache.completeMarker.Auto())
            {
                build.job.Complete();
            }
            int count = build.instanceCount;
            if (count > instancesHandle.buffer.count)
            {
                throw new InvalidOperationException("A CPU draw list outgrew its record-time instance capacity.");
            }
            int fadeCount = build.fadeCount;
            if (fadeCount > 0 && (fadesHandle.buffer == null || fadeCount > fadesHandle.buffer.count))
            {
                throw new InvalidOperationException("A CPU draw list outgrew its record-time fading capacity.");
            }
            if (count == 0)
            {
                return;
            }
            using (cache.uploadMarker.Auto())
            {
                commands.SetBufferData(instancesHandle.buffer, build.instanceToEntity, 0, 0, count);
                if (fadeCount > 0)
                {
                    commands.SetBufferData(fadesHandle.buffer, build.instanceFade, 0, 0, fadeCount);
                }
            }
        }

        private static long BufferBytes(in BufferHandle handle) => handle.buffer != null ? (long)handle.buffer.count * handle.buffer.stride : 0L;

        internal void SubmitMeshDrawList(CommandBuffer commands, RGProfiles profiles, MeshPassCache cache, in MeshDrawListBuild build, in BufferHandle instancesHandle, in BufferHandle fadesHandle,
            in MeshWorldGPUTables tables, in MeshMotionBinding motion, int viewIndex = 0, MeshWorldStats stats = null)
        {
            if (build.draws.Length == 0)
            {
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
                stats?.RecordDrawList(cache.desc.token, "CPUDirect", viewIndex, 0, 0, 0L,
                    BufferBytes(instancesHandle), BufferBytes(fadesHandle));
#endif
                return;
            }
            using var cpuDraw = cache.drawMarker.Auto();
            ProfilingSampler marker = profiles.Stage(MeshDrawProfiling.DrawSampler(cache.desc, false));
            marker.Begin(commands);
            bool dithering = false;
            int drawCalls = 0;
            try
            {
                m_Properties.Clear();
                m_Properties.SetBuffer(MeshShaderIDs.InstanceToEntity, instancesHandle.buffer);
                if (build.fadeCount > 0)
                {
                    m_Properties.SetBuffer(MeshShaderIDs.InstanceFade, fadesHandle.buffer);
                    m_Properties.SetInt(MeshShaderIDs.InstanceFadeBase, build.fadeBase);
                }
                m_Properties.SetBuffer(MeshShaderIDs.EntityTransforms, tables.version.matricesHandle.buffer);
                m_Properties.SetBuffer(MeshShaderIDs.EntityRenderingLayers, tables.renderingLayersHandle.buffer);
                (motion.isValid ? motion : new MeshMotionBinding(tables.version, null)).Bind(m_Properties);
                foreach (MeshDrawCall draw in build.draws)
                {
                    MeshDrawCommandBinding binding = cache.GetBinding(draw.command);
                    if (binding.mesh == null || binding.material == null)
                    {
                        cache.ReportMissing(draw.command);
                        continue;
                    }
                    if (draw.fading != dithering)
                    {
                        dithering = draw.fading;
                        commands.SetKeyword(s_LodDither, dithering);
                    }
                    m_Properties.SetInt(MeshShaderIDs.InstanceOffset, draw.instanceOffset);
                    commands.DrawMeshInstancedProcedural(binding.mesh, binding.submesh, binding.material, binding.passIndex, draw.instanceCount, m_Properties);
                    drawCalls++;
                }
            }
            finally
            {
                if (dithering)
                {
                    commands.SetKeyword(s_LodDither, false);
                }
                marker.End(commands);
            }
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
            stats?.RecordDrawList(cache.desc.token, "CPUDirect", viewIndex, drawCalls, build.instanceCount, 0L,
                BufferBytes(instancesHandle), BufferBytes(fadesHandle));
#endif
        }

        /// <summary>Logical release when the graph is dropped; the buffer returns to the pool after native submit.</summary>
        internal void Retire(in BufferHandle bufferHandle)
        {
            if (bufferHandle.buffer != null)
            {
                m_Retired.Add(bufferHandle);
            }
        }

        internal void FlushRetired(ResourceReuseFence reuseFence)
        {
            foreach (BufferHandle bufferHandle in m_Retired)
            {
                m_Pool.ReleaseBuffer(bufferHandle, reuseFence);
            }
            m_Retired.Clear();
        }

        public void Dispose() => FlushRetired(default);
    }
}
