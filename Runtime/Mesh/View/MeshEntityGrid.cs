using System;
using System.Runtime.InteropServices;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using InfinityTech.Core.Geometry;

namespace InfinityTech.Rendering.MeshPipeline
{
    internal struct MeshGridCell
    {
        public BoundingBox bounds;
        public int entityStart;
        public int entityCount;
        public uint unionLayerMask;
        public ulong unionSceneMask;
        public uint unionRenderingLayerMask;
    }

    internal struct MeshGridEntry : IComparable<MeshGridEntry>
    {
        public ulong key;
        public int entity;

        public int CompareTo(MeshGridEntry other)
        {
            int cmp = key.CompareTo(other.key);
            return cmp != 0 ? cmp : entity.CompareTo(other.entity);
        }
    }

    internal static class MeshGridBuildCore
    {
        public const float CellSize = 16f;
        public const float InvCellSize = 1f / CellSize;
        public const int MaxEntitiesPerCell = 128;
        public const int MaxCoordAbs = 524287;
        public const int CoordOffset = 524288;

        public static ulong ComputeKey(in BoundingBox bound)
        {
            if (!math.all(math.isfinite(bound.center))
                || !math.all(math.isfinite(bound.extents))
                || math.cmax(bound.extents) > CellSize)
            {
                return ulong.MaxValue;
            }
            int3 coord = (int3)math.floor(bound.center * InvCellSize);
            if (math.cmax(math.abs(coord)) > MaxCoordAbs)
            {
                return ulong.MaxValue;
            }
            ulong ux = (ulong)(uint)(coord.x + CoordOffset);
            ulong uy = (ulong)(uint)(coord.y + CoordOffset);
            ulong uz = (ulong)(uint)(coord.z + CoordOffset);
            return (ux << 40) | (uy << 20) | uz;
        }

        public static void EmitCells(
            ref NativeList<MeshGridEntry> entries,
            in NativeArray<MeshEntity> entities,
            in NativeArray<BoundingBox> bounds,
            ref NativeList<MeshGridCell> cells,
            ref NativeList<int> cellEntities)
        {
            cells.Clear();
            cellEntities.Clear();
            int count = entries.Length;
            if (count == 0)
            {
                return;
            }

            entries.AsArray().Sort();

            int cursor = 0;
            while (cursor < count)
            {
                ulong key = entries[cursor].key;
                int maxRun = key == ulong.MaxValue ? 1 : MaxEntitiesPerCell;
                int runEnd = cursor + 1;
                while (runEnd < count && entries[runEnd].key == key && runEnd - cursor < maxRun)
                {
                    runEnd++;
                }

                int firstEntity = entries[cursor].entity;
                BoundingBox firstBound = bounds[firstEntity];
                float3 bmin = firstBound.center - firstBound.extents;
                float3 bmax = firstBound.center + firstBound.extents;
                MeshEntityDesc firstDesc = entities[firstEntity].desc;
                uint unionLayer = unchecked((uint)firstDesc.layerMask);
                ulong unionScene = firstDesc.sceneCullingMask;
                uint unionRendering = firstDesc.renderingLayerMask;

                int entityStart = cellEntities.Length;
                cellEntities.Add(firstEntity);

                for (int i = cursor + 1; i < runEnd; ++i)
                {
                    int entity = entries[i].entity;
                    BoundingBox bound = bounds[entity];
                    bmin = math.min(bmin, bound.center - bound.extents);
                    bmax = math.max(bmax, bound.center + bound.extents);
                    MeshEntityDesc desc = entities[entity].desc;
                    unionLayer |= unchecked((uint)desc.layerMask);
                    unionScene |= desc.sceneCullingMask;
                    unionRendering |= desc.renderingLayerMask;
                    cellEntities.Add(entity);
                }

                cells.Add(new MeshGridCell
                {
                    bounds = new BoundingBox((bmin + bmax) * 0.5f, (bmax - bmin) * 0.5f),
                    entityStart = entityStart,
                    entityCount = runEnd - cursor,
                    unionLayerMask = unionLayer,
                    unionSceneMask = unionScene,
                    unionRenderingLayerMask = unionRendering
                });
                cursor = runEnd;
            }
        }
    }

    [BurstCompile]
    internal struct MeshBuildStaticGridJob : IJob
    {
        [ReadOnly] public NativeArray<MeshEntity> entities;
        [ReadOnly] public NativeArray<uint> entityGenerations;
        [ReadOnly] public NativeArray<int> entityToDynamic;
        [ReadOnly] public NativeArray<BoundingBox> bounds;
        public NativeList<MeshGridEntry> entries;
        public NativeList<MeshGridCell> cells;
        public NativeList<int> cellEntities;

        public void Execute()
        {
            entries.Clear();
            for (int e = 0; e < entities.Length; ++e)
            {
                if ((entityGenerations[e] & 1u) == 0u || entityToDynamic[e] >= 0)
                {
                    continue;
                }
                MeshEntity record = entities[e];
                if (record.elementSetIndex < 0 || (record.desc.flags & EMeshEntityFlags.Visible) == 0)
                {
                    continue;
                }
                entries.Add(new MeshGridEntry
                {
                    key = MeshGridBuildCore.ComputeKey(bounds[e]),
                    entity = e
                });
            }
            MeshGridBuildCore.EmitCells(ref entries, entities, bounds, ref cells, ref cellEntities);
        }
    }

    [BurstCompile]
    internal struct MeshBuildDynamicGridJob : IJob
    {
        [ReadOnly] public NativeArray<int> dynamicToEntity;
        [ReadOnly] public NativeArray<MeshEntity> entities;
        [ReadOnly] public NativeArray<uint> entityGenerations;
        [ReadOnly] public NativeArray<BoundingBox> bounds;
        public NativeList<MeshGridEntry> entries;
        public NativeList<MeshGridCell> cells;
        public NativeList<int> cellEntities;

        public void Execute()
        {
            entries.Clear();
            for (int i = 0; i < dynamicToEntity.Length; ++i)
            {
                int e = dynamicToEntity[i];
                if ((entityGenerations[e] & 1u) == 0u)
                {
                    continue;
                }
                MeshEntity record = entities[e];
                if (record.elementSetIndex < 0 || (record.desc.flags & EMeshEntityFlags.Visible) == 0)
                {
                    continue;
                }
                entries.Add(new MeshGridEntry
                {
                    key = MeshGridBuildCore.ComputeKey(bounds[e]),
                    entity = e
                });
            }
            MeshGridBuildCore.EmitCells(ref entries, entities, bounds, ref cells, ref cellEntities);
        }
    }

    /// <summary>
    /// Separately cached static and dynamic spatial cell grids for multi-view CPU culling. Static cells rebuild only on
    /// structural changes or static pose writes; dynamic cells rebuild on structural changes or dynamic transform updates.
    /// </summary>
    internal sealed class MeshEntityGrid : IDisposable
    {
        NativeList<MeshGridCell> m_StaticCells;
        NativeList<int> m_StaticEntities;
        NativeList<MeshGridCell> m_DynamicCells;
        NativeList<int> m_DynamicEntities;
        NativeList<MeshGridEntry> m_ScratchEntries;
        int m_StaticStructuralRevision = -1;
        ulong m_StaticPoseRevision = ulong.MaxValue;
        int m_DynamicStructuralRevision = -1;
        ulong m_DynamicTransformRevision = ulong.MaxValue;
        bool m_Disposed;

#if UNITY_EDITOR || DEVELOPMENT_BUILD
        internal int staticBuildCount { get; private set; }
        internal int dynamicBuildCount { get; private set; }

        internal long ReadCpuBytes()
        {
            return (long)(m_StaticCells.Length + m_DynamicCells.Length) * Marshal.SizeOf<MeshGridCell>()
                + (long)(m_StaticEntities.Length + m_DynamicEntities.Length) * sizeof(int);
        }
#endif

        internal NativeArray<MeshGridCell> staticCells => m_StaticCells.AsArray();
        internal NativeArray<int> staticEntities => m_StaticEntities.AsArray();
        internal NativeArray<MeshGridCell> dynamicCells => m_DynamicCells.AsArray();
        internal NativeArray<int> dynamicEntities => m_DynamicEntities.AsArray();

        internal MeshEntityGrid()
        {
            m_StaticCells = new NativeList<MeshGridCell>(64, Allocator.Persistent);
            m_StaticEntities = new NativeList<int>(1024, Allocator.Persistent);
            m_DynamicCells = new NativeList<MeshGridCell>(16, Allocator.Persistent);
            m_DynamicEntities = new NativeList<int>(256, Allocator.Persistent);
            m_ScratchEntries = new NativeList<MeshGridEntry>(1024, Allocator.Persistent);
        }

        internal void EnsureUpdated(MeshWorld world)
        {
            if (m_StaticStructuralRevision != world.structuralRevision || m_StaticPoseRevision != world.staticPoseRevision)
            {
                new MeshBuildStaticGridJob
                {
                    entities = world.entities,
                    entityGenerations = world.entityGenerations,
                    entityToDynamic = world.entityToDynamic,
                    bounds = world.entityBounds,
                    entries = m_ScratchEntries,
                    cells = m_StaticCells,
                    cellEntities = m_StaticEntities
                }.Run();
                m_StaticStructuralRevision = world.structuralRevision;
                m_StaticPoseRevision = world.staticPoseRevision;
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                staticBuildCount++;
#endif
            }

            if (m_DynamicStructuralRevision != world.structuralRevision || m_DynamicTransformRevision != world.transformRevision)
            {
                if (world.dynamicEntityCount == 0)
                {
                    m_DynamicCells.Clear();
                    m_DynamicEntities.Clear();
                }
                else
                {
                    new MeshBuildDynamicGridJob
                    {
                        dynamicToEntity = world.dynamicToEntity,
                        entities = world.entities,
                        entityGenerations = world.entityGenerations,
                        bounds = world.entityBounds,
                        entries = m_ScratchEntries,
                        cells = m_DynamicCells,
                        cellEntities = m_DynamicEntities
                    }.Run();
                }
                m_DynamicStructuralRevision = world.structuralRevision;
                m_DynamicTransformRevision = world.transformRevision;
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                dynamicBuildCount++;
#endif
            }
        }

        public void Dispose()
        {
            if (m_Disposed)
            {
                return;
            }
            m_Disposed = true;
            m_StaticCells.Dispose();
            m_StaticEntities.Dispose();
            m_DynamicCells.Dispose();
            m_DynamicEntities.Dispose();
            m_ScratchEntries.Dispose();
        }
    }
}
