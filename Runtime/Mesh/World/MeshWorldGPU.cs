using System.Runtime.InteropServices;
using Unity.Collections;
using Unity.Mathematics;
using InfinityTech.Rendering.GPUResource;

namespace InfinityTech.Rendering.MeshPipeline
{
    /// <summary>
    /// The entity and element-set tables a draw list binds, frozen when the draw list is created. The transform version is
    /// retained for the draw list's lifetime; the columns are replaced atomically by residency and never written in place
    /// while referenced by recorded work.
    /// </summary>
    internal readonly struct MeshWorldGPUTables
    {
        internal readonly BufferHandle boundsCenterHandle, boundsExtentHandle, renderingLayersHandle, entityElementSetHandle, elementSetLevelRangesHandle;
        internal readonly MeshTransformVersion version;
        internal readonly int entityCount;
        internal bool isValid => renderingLayersHandle.buffer != null
            && entityElementSetHandle.buffer != null
            && elementSetLevelRangesHandle.buffer != null
            && version != null;

        internal MeshWorldGPUTables(MeshWorldGPU gpu, int entityCount)
        {
            boundsCenterHandle = gpu.boundsCenterHandle;
            boundsExtentHandle = gpu.boundsExtentHandle;
            renderingLayersHandle = gpu.renderingLayersHandle;
            entityElementSetHandle = gpu.entityElementSetHandle;
            elementSetLevelRangesHandle = gpu.elementSetLevelRangesHandle;
            version = gpu.transformVersions.current;
            this.entityCount = entityCount;
        }
    }

    /// <summary>
    /// Resident GPU entity and deduplicated element-set columns, uploaded by dirty pages / revisions. Transform matrices live
    /// in immutable transform versions; the columns here hold world bounds (for GPU occlusion refinement), rendering layers
    /// (for raster shading), per-entity (elementSetIndex, flags), and per-set per-level (globalOffset, count) slices.
    /// </summary>
    internal sealed class MeshWorldGPU
    {
        private readonly MeshWorld m_World;
        private readonly ResourcePool m_Pool;
        internal readonly MeshTransformVersionCache transformVersions;
        private int m_Capacity;
        private int m_SetRangeCapacity;
        private ulong m_UploadedSetRangesRevision = ulong.MaxValue;

        internal BufferHandle boundsCenterHandle, boundsExtentHandle, renderingLayersHandle, entityElementSetHandle, elementSetLevelRangesHandle;
        internal int capacity => m_Capacity;

        internal MeshWorldGPU(MeshWorld world, ResourcePool pool)
        {
            m_World = world;
            m_Pool = pool;
            transformVersions = new MeshTransformVersionCache(pool, world.meshDrawShader);
        }

        internal MeshWorldGPUTables Snapshot() => new MeshWorldGPUTables(this, m_World.entityHighWater);

        internal void Update()
        {
            if (m_World.isUpdating)
            {
                throw new System.InvalidOperationException("GPU residency cannot observe an open MeshWorldUpdate.");
            }
            using (MeshCpuMarkers.s_UpdateMeshWorldGPU.Auto())
            using (MeshCpuMarkers.s_ResidencyGate.Auto())
            using (var dirtyRuns = new NativeList<int2>(8, Allocator.Temp))
            {
                if (transformVersions.current == null || transformVersions.current.revision != m_World.transformRevision)
                {
                    using (MeshCpuMarkers.s_CollectDirtyRuns.Auto())
                    {
                        m_World.CollectTransformDirtyRuns(dirtyRuns);
                    }
                    using (MeshCpuMarkers.s_PrepareTransformVersion.Auto())
                    {
                        transformVersions.Prepare(m_World, dirtyRuns);
                    }
                }
                m_World.ClearTransformDirty();

                int needed = math.max(64, m_World.entityHighWater);
                bool recreate = m_Capacity < needed || renderingLayersHandle.buffer == null || entityElementSetHandle.buffer == null;
                if (!recreate && m_World.hasEntityDirty)
                {
                    using (MeshCpuMarkers.s_CanWriteBuffer.Auto())
                    {
                        recreate = !m_Pool.CanWriteBuffer(boundsCenterHandle) || !m_Pool.CanWriteBuffer(boundsExtentHandle)
                            || !m_Pool.CanWriteBuffer(renderingLayersHandle) || !m_Pool.CanWriteBuffer(entityElementSetHandle);
                    }
                }
                if (recreate)
                {
                    using (MeshCpuMarkers.s_RecreateColumns.Auto())
                    {
                        Recreate(math.max(needed, m_Capacity));
                    }
                }
                else if (m_World.hasEntityDirty)
                {
                    dirtyRuns.Clear();
                    using (MeshCpuMarkers.s_CollectDirtyRuns.Auto())
                    {
                        m_World.CollectEntityDirtyRuns(dirtyRuns);
                    }
                    foreach (int2 run in dirtyRuns)
                    {
                        Upload(run.x, run.y);
                    }
                }
                m_World.ClearEntityDirty();

                UpdateSetRanges();
            }
        }

        private void UpdateSetRanges()
        {
            int needed = math.max(64, m_World.elementSetHighWater * MeshLODChain.MaxLevels);
            bool stale = m_UploadedSetRangesRevision != m_World.setRangesRevision
                || elementSetLevelRangesHandle.buffer == null
                || m_SetRangeCapacity < needed;
            if (!stale)
            {
                return;
            }
            bool canWrite = elementSetLevelRangesHandle.buffer != null
                && m_SetRangeCapacity >= needed
                && m_Pool.CanWriteBuffer(elementSetLevelRangesHandle);
            if (!canWrite)
            {
                BufferHandle oldHandle = elementSetLevelRangesHandle;
                int newCapacity = math.max(needed, m_SetRangeCapacity);
                BufferHandle nextHandle = default;
                try
                {
                    nextHandle = m_Pool.GetBuffer(new BufferDescriptor(newCapacity, sizeof(uint) * 2) { name = "ElementSetLevelRanges" });
                    elementSetLevelRangesHandle = nextHandle;
                    UploadSetRanges();
                }
                catch
                {
                    elementSetLevelRangesHandle = oldHandle;
                    Release(nextHandle);
                    throw;
                }
                Release(oldHandle);
                m_SetRangeCapacity = newCapacity;
            }
            else
            {
                UploadSetRanges();
            }
            m_UploadedSetRangesRevision = m_World.setRangesRevision;
        }

        private void UploadSetRanges()
        {
            int highWater = m_World.elementSetHighWater;
            if (highWater <= 0)
            {
                return;
            }
            int count = highWater * MeshLODChain.MaxLevels;
            var ranges = new NativeArray<uint2>(count, Allocator.Temp, NativeArrayOptions.UninitializedMemory);
            var sets = m_World.elementSets;
            for (int s = 0; s < highWater; ++s)
            {
                int baseIndex = s * MeshLODChain.MaxLevels;
                if (!m_World.IsElementSetSlotLive(s))
                {
                    for (int l = 0; l < MeshLODChain.MaxLevels; ++l)
                    {
                        ranges[baseIndex + l] = default;
                    }
                    continue;
                }
                MeshElementSet set = sets[s];
                for (int l = 0; l < MeshLODChain.MaxLevels; ++l)
                {
                    set.GetLevelRange(l, out int offset, out int len);
                    ranges[baseIndex + l] = new uint2((uint)offset, (uint)len);
                }
            }
            elementSetLevelRangesHandle.buffer.SetData(ranges, 0, 0, count);
            m_World.stats.uploadedBytes += (long)count * sizeof(uint) * 2;
            ranges.Dispose();
        }

        private void Recreate(int newCapacity)
        {
            var old = (boundsCenterHandle, boundsExtentHandle, renderingLayersHandle, entityElementSetHandle);
            BufferHandle centerHandle = default, extent = default, rendering = default, elementSet = default;
            try
            {
                centerHandle = m_Pool.GetBuffer(new BufferDescriptor(newCapacity, Marshal.SizeOf<float4>()) { name = "EntityBoundsCenter" });
                extent = m_Pool.GetBuffer(new BufferDescriptor(newCapacity, Marshal.SizeOf<float4>()) { name = "EntityBoundsExtent" });
                rendering = m_Pool.GetBuffer(new BufferDescriptor(newCapacity, sizeof(uint)) { name = "EntityRenderingLayers" });
                elementSet = m_Pool.GetBuffer(new BufferDescriptor(newCapacity, sizeof(uint) * 2) { name = "EntityElementSet" });
                (boundsCenterHandle, boundsExtentHandle, renderingLayersHandle, entityElementSetHandle) = (centerHandle, extent, rendering, elementSet);
                Upload(0, m_World.entityHighWater);
            }
            catch
            {
                (boundsCenterHandle, boundsExtentHandle, renderingLayersHandle, entityElementSetHandle) = old;
                Release(centerHandle);
                Release(extent);
                Release(rendering);
                Release(elementSet);
                throw;
            }
            Release(old.boundsCenterHandle);
            Release(old.boundsExtentHandle);
            Release(old.renderingLayersHandle);
            Release(old.entityElementSetHandle);
            m_Capacity = newCapacity;
        }

        private void Release(BufferHandle bufferHandle)
        {
            if (bufferHandle.buffer != null)
            {
                m_Pool.ReleaseBuffer(bufferHandle);
            }
        }

        private void Upload(int begin, int end)
        {
            end = math.min(end, m_World.entityHighWater);
            int count = end - begin;
            if (count <= 0)
            {
                return;
            }
            using (MeshCpuMarkers.s_UploadColumns.Auto())
            {
                var centers = new NativeArray<float4>(count, Allocator.Temp, NativeArrayOptions.UninitializedMemory);
                var extents = new NativeArray<float4>(count, Allocator.Temp, NativeArrayOptions.UninitializedMemory);
                var rendering = new NativeArray<uint>(count, Allocator.Temp, NativeArrayOptions.UninitializedMemory);
                var elementSets = new NativeArray<uint2>(count, Allocator.Temp, NativeArrayOptions.UninitializedMemory);
                var entities = m_World.entities;
                var bounds = m_World.entityBounds;
                for (int i = begin; i < end; ++i)
                {
                    int local = i - begin;
                    if (!m_World.IsEntitySlotLive(i))
                    {
                        centers[local] = default;
                        extents[local] = default;
                        rendering[local] = 0u;
                        elementSets[local] = new uint2(0xFFFFFFFFu, 0u);
                        continue;
                    }
                    MeshEntity entity = entities[i];
                    centers[local] = new float4(bounds[i].center, 0);
                    extents[local] = new float4(bounds[i].extents, 0);
                    rendering[local] = entity.desc.renderingLayerMask;
                    elementSets[local] = new uint2(math.asuint(entity.elementSetIndex), (uint)entity.desc.flags);
                }
                boundsCenterHandle.buffer.SetData(centers, 0, begin, count);
                boundsExtentHandle.buffer.SetData(extents, 0, begin, count);
                renderingLayersHandle.buffer.SetData(rendering, 0, begin, count);
                entityElementSetHandle.buffer.SetData(elementSets, 0, begin, count);
                m_World.stats.uploadedBytes += (long)count * (Marshal.SizeOf<float4>() * 2 + sizeof(uint) * 3);
                centers.Dispose();
                extents.Dispose();
                rendering.Dispose();
                elementSets.Dispose();
            }
        }

        internal void Dispose()
        {
            transformVersions.Dispose();
            Release(boundsCenterHandle);
            Release(boundsExtentHandle);
            Release(renderingLayersHandle);
            Release(entityElementSetHandle);
            Release(elementSetLevelRangesHandle);
            boundsCenterHandle = boundsExtentHandle = renderingLayersHandle = entityElementSetHandle = elementSetLevelRangesHandle = default;
            m_Capacity = 0;
            m_SetRangeCapacity = 0;
            m_UploadedSetRangesRevision = ulong.MaxValue;
        }
    }
}
