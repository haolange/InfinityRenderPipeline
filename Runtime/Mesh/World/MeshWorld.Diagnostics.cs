#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Unity.Mathematics;
using InfinityTech.Core.Geometry;
using InfinityTech.Rendering.GPUResource;

namespace InfinityTech.Rendering.MeshPipeline
{
    internal struct MeshListDrawStat
    {
        public string passToken;
        public string backend;
        public int viewIndex;
        public int drawCount;
        public int instanceCount;
        public long indirectArgsBytes;
        public long instanceToEntityBytes;
        public long instanceFadeBytes;
    }

    internal struct MeshPassMemorySnapshot
    {
        public string passName;
        public string passToken;
        public int memberEntityCount;
        public int maxInstanceCount;
        public int maxFadingInstanceCount;
        public int commandCount;
        public int commandHighWater;
        public int setElementLength;
        public long elementToCommandCpuBytes;
        public long setInfoCpuBytes;
        public long entityActiveSetCpuBytes;
        public long commandsCpuBytes;
        public long commandGeometryCpuBytes;
        public long cpuTotalBytes;
        public long elementToCommandGpuBytes;
        public long gpuTotalBytes;
        public long estimatedGpuListPayloadBytes;
        public long estimatedCpuListInstanceBytes;
    }

    internal sealed class MeshWorldMemorySnapshot
    {
        public int entityCount;
        public int entityHighWater;
        public int elementSetCount;
        public int elementSetHighWater;
        public int setElementCount;
        public int setElementHighWater;
        public int sectionCount;
        public int materialCount;
        public int dynamicCount;
        public long entitiesCpuBytes;
        public long entityTransformsCpuBytes;
        public long entityBoundsCpuBytes;
        public long elementSetsCpuBytes;
        public long setElementsCpuBytes;
        public long sectionsCpuBytes;
        public long materialsCpuBytes;
        public long gridCpuBytes;
        public long worldCpuTotalBytes;
        public int gpuEntityCapacity;
        public long worldGpuColumnsBytes;
        public int transformVersionCount;
        public long transformVersionGpuBytes;
        public long passCpuTotalBytes;
        public long passGpuTotalBytes;
        public long worldAndPassCpuTotalBytes;
        public long worldAndPassGpuTotalBytes;
        public readonly List<MeshPassMemorySnapshot> passes = new List<MeshPassMemorySnapshot>(16);
    }

    public sealed partial class MeshWorld
    {
        static long BufferBytes(in BufferHandle handle) => handle.buffer != null ? (long)handle.buffer.count * handle.buffer.stride : 0L;

        internal MeshWorldMemorySnapshot ReadMemorySnapshot()
        {
            var snapshot = new MeshWorldMemorySnapshot
            {
                entityCount = entityCount,
                entityHighWater = entityHighWater,
                elementSetCount = elementSetCount,
                elementSetHighWater = elementSetHighWater,
                setElementCount = setElementCount,
                setElementHighWater = setElementHighWater,
                sectionCount = sectionCount,
                materialCount = materialCount,
                dynamicCount = dynamicEntityCount,
                entitiesCpuBytes = m_Entities.UsedBytes(),
                entityTransformsCpuBytes = (long)m_EntityTransforms.Length * Marshal.SizeOf<float4x4>(),
                entityBoundsCpuBytes = (long)m_EntityBounds.Length * Marshal.SizeOf<BoundingBox>(),
                elementSetsCpuBytes = m_ElementSets.UsedBytes(),
                setElementsCpuBytes = (long)m_SetElements.Length * Marshal.SizeOf<MeshElementSetElement>(),
                sectionsCpuBytes = m_Sections.UsedBytes(),
                materialsCpuBytes = m_Materials.UsedBytes(),
                gridCpuBytes = m_Grid.ReadCpuBytes(),
                gpuEntityCapacity = m_Gpu.capacity,
                worldGpuColumnsBytes = BufferBytes(m_Gpu.boundsCenterHandle)
                    + BufferBytes(m_Gpu.boundsExtentHandle)
                    + BufferBytes(m_Gpu.renderingLayersHandle)
                    + BufferBytes(m_Gpu.entityElementSetHandle)
                    + BufferBytes(m_Gpu.elementSetLevelRangesHandle),
                transformVersionCount = m_Gpu.transformVersions.versionCount,
                transformVersionGpuBytes = m_Gpu.transformVersions.current != null
                    ? BufferBytes(m_Gpu.transformVersions.current.matricesHandle) + BufferBytes(m_Gpu.transformVersions.current.generationsHandle)
                    : 0L
            };
            snapshot.worldCpuTotalBytes = snapshot.entitiesCpuBytes + snapshot.entityTransformsCpuBytes + snapshot.entityBoundsCpuBytes
                + (long)m_EntityToDynamic.Length * sizeof(int) + snapshot.elementSetsCpuBytes + snapshot.setElementsCpuBytes
                + snapshot.sectionsCpuBytes + snapshot.materialsCpuBytes + snapshot.gridCpuBytes;

            foreach (MeshPassCache cache in m_PassCaches)
            {
                MeshPassMemorySnapshot pass = cache.ReadMemorySnapshot();
                snapshot.passes.Add(pass);
                snapshot.passCpuTotalBytes += pass.cpuTotalBytes;
                snapshot.passGpuTotalBytes += pass.gpuTotalBytes;
            }
            snapshot.worldAndPassCpuTotalBytes = snapshot.worldCpuTotalBytes + snapshot.passCpuTotalBytes;
            snapshot.worldAndPassGpuTotalBytes = snapshot.worldGpuColumnsBytes + snapshot.passGpuTotalBytes;
            return snapshot;
        }
    }
}
#endif
