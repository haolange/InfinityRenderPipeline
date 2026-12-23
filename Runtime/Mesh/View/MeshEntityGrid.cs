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

    internal struct MeshGridEntry
    {
        public ulong key;
        public int entity;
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

        public static void Build(
            bool dynamic,
            in NativeArray<MeshEntity> entities,
            in NativeArray<uint> generations,
            in NativeArray<int> entityToDynamic,
            in NativeArray<int> dynamicToEntity,
            in NativeArray<BoundingBox> bounds,
            ref NativeList<MeshGridEntry> entries,
            ref NativeList<MeshGridEntry> scratch,
            ref NativeList<MeshGridCell> cells,
            ref NativeList<int> cellEntities)
        {
            entries.Clear();
            if (!dynamic)
            {
                for (int e = 0; e < entities.Length; ++e)
                {
                    if ((generations[e] & 1u) == 0u || entityToDynamic[e] >= 0)
                    {
                        continue;
                    }
                    AddIfMember(e, entities, bounds, ref entries);
                }
            }
            else
            {
                for (int i = 0; i < dynamicToEntity.Length; ++i)
                {
                    int e = dynamicToEntity[i];
                    if ((generations[e] & 1u) == 0u)
                    {
                        continue;
                    }
                    AddIfMember(e, entities, bounds, ref entries);
                }
            }
            RadixSort(ref entries, ref scratch);
            EmitCells(ref entries, entities, bounds, ref cells, ref cellEntities);
        }

        private static void AddIfMember(int entity, in NativeArray<MeshEntity> entities, in NativeArray<BoundingBox> bounds, ref NativeList<MeshGridEntry> entries)
        {
            MeshEntity record = entities[entity];
            if (record.elementSetIndex < 0 || (record.desc.flags & EMeshEntityFlags.Visible) == 0)
            {
                return;
            }
            entries.Add(new MeshGridEntry
            {
                key = ComputeKey(bounds[entity]),
                entity = entity
            });
        }

        // Stable LSD radix: entity index first, then the cell key, so equal keys keep ascending entity order.
        private static unsafe void RadixSort(ref NativeList<MeshGridEntry> entries, ref NativeList<MeshGridEntry> scratch)
        {
            int count = entries.Length;
            if (count <= 1)
            {
                return;
            }
            scratch.Resize(count, NativeArrayOptions.UninitializedMemory);
            bool inScratch = false;
            for (int shift = 0; shift < 32; shift += 8)
            {
                inScratch = CountingPass(ref entries, ref scratch, count, shift, false, inScratch);
            }
            for (int shift = 0; shift < 64; shift += 8)
            {
                inScratch = CountingPass(ref entries, ref scratch, count, shift, true, inScratch);
            }
            if (inScratch)
            {
                for (int i = 0; i < count; ++i)
                {
                    entries[i] = scratch[i];
                }
            }
        }

        private static unsafe bool CountingPass(ref NativeList<MeshGridEntry> entries, ref NativeList<MeshGridEntry> scratch, int count, int shift, bool key, bool inScratch)
        {
            NativeArray<MeshGridEntry> src = inScratch ? scratch.AsArray() : entries.AsArray();
            NativeArray<MeshGridEntry> dst = inScratch ? entries.AsArray() : scratch.AsArray();
            int* hist = stackalloc int[256];
            for (int d = 0; d < 256; ++d)
            {
                hist[d] = 0;
            }
            for (int i = 0; i < count; ++i)
            {
                hist[Digit(src[i], shift, key)]++;
            }
            int sum = 0;
            for (int d = 0; d < 256; ++d)
            {
                int n = hist[d];
                hist[d] = sum;
                sum += n;
            }
            for (int i = 0; i < count; ++i)
            {
                dst[hist[Digit(src[i], shift, key)]++] = src[i];
            }
            return !inScratch;
        }

        private static byte Digit(in MeshGridEntry entry, int shift, bool key)
            => key ? (byte)(entry.key >> shift) : (byte)((uint)entry.entity >> shift);

        // entries are already ordered by (key, entity). Oversized keys stay one entity per cell.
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
    internal struct MeshBuildGridJob : IJob
    {
        public bool dynamic;
        [ReadOnly] public NativeArray<MeshEntity> entities;
        [ReadOnly] public NativeArray<uint> entityGenerations;
        [ReadOnly] public NativeArray<int> entityToDynamic;
        [ReadOnly] public NativeArray<int> dynamicToEntity;
        [ReadOnly] public NativeArray<BoundingBox> bounds;
        public NativeList<MeshGridEntry> entries;
        public NativeList<MeshGridEntry> scratch;
        public NativeList<MeshGridCell> cells;
        public NativeList<int> cellEntities;
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
        public NativeArray<int> buildCount;
#endif

        public void Execute()
        {
            MeshGridBuildCore.Build(dynamic, entities, entityGenerations, entityToDynamic, dynamicToEntity, bounds,
                ref entries, ref scratch, ref cells, ref cellEntities);
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
            if (buildCount.IsCreated)
            {
                buildCount[0]++;
            }
#endif
        }
    }

    /// <summary>
    /// Separately cached static and dynamic spatial cell grids. Each half rebuilds only when its own revision changes,
    /// on a worker, after the facts it reads have been published.
    /// </summary>
    internal sealed class MeshEntityGrid : IDisposable
    {
        private NativeList<MeshGridCell> m_StaticCells;
        private NativeList<int> m_StaticEntities;
        private NativeList<MeshGridCell> m_DynamicCells;
        private NativeList<int> m_DynamicEntities;
        private NativeList<MeshGridEntry> m_StaticEntries;
        private NativeList<MeshGridEntry> m_StaticScratch;
        private NativeList<MeshGridEntry> m_DynamicEntries;
        private NativeList<MeshGridEntry> m_DynamicScratch;
        private JobHandle m_BuildHandle;
        private JobHandle m_Readers;
        private int m_ScheduledStatic = int.MinValue;
        private int m_ScheduledDynamic = int.MinValue;
        private bool m_Disposed;
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
        private NativeArray<int> m_StaticBuildCount;
        private NativeArray<int> m_DynamicBuildCount;
#endif

        internal NativeArray<MeshGridCell> staticCells => m_StaticCells.AsArray();
        internal NativeArray<int> staticEntities => m_StaticEntities.AsArray();
        internal NativeArray<MeshGridCell> dynamicCells => m_DynamicCells.AsArray();
        internal NativeArray<int> dynamicEntities => m_DynamicEntities.AsArray();
        internal NativeList<MeshGridCell> staticCellList => m_StaticCells;
        internal NativeList<int> staticCellEntityList => m_StaticEntities;
        internal NativeList<MeshGridCell> dynamicCellList => m_DynamicCells;
        internal NativeList<int> dynamicCellEntityList => m_DynamicEntities;

#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
        internal int staticBuildCount => m_StaticBuildCount[0];
        internal int dynamicBuildCount => m_DynamicBuildCount[0];

        internal long ReadCpuBytes()
        {
            return (long)(m_StaticCells.Length + m_DynamicCells.Length) * Marshal.SizeOf<MeshGridCell>()
                + (long)(m_StaticEntities.Length + m_DynamicEntities.Length) * sizeof(int);
        }
#endif

        internal MeshEntityGrid()
        {
            m_StaticCells = new NativeList<MeshGridCell>(64, Allocator.Persistent);
            m_StaticEntities = new NativeList<int>(1024, Allocator.Persistent);
            m_DynamicCells = new NativeList<MeshGridCell>(16, Allocator.Persistent);
            m_DynamicEntities = new NativeList<int>(256, Allocator.Persistent);
            m_StaticEntries = new NativeList<MeshGridEntry>(1024, Allocator.Persistent);
            m_StaticScratch = new NativeList<MeshGridEntry>(1024, Allocator.Persistent);
            m_DynamicEntries = new NativeList<MeshGridEntry>(256, Allocator.Persistent);
            m_DynamicScratch = new NativeList<MeshGridEntry>(256, Allocator.Persistent);
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
            m_StaticBuildCount = new NativeArray<int>(1, Allocator.Persistent, NativeArrayOptions.ClearMemory);
            m_DynamicBuildCount = new NativeArray<int>(1, Allocator.Persistent, NativeArrayOptions.ClearMemory);
#endif
        }

        internal JobHandle ScheduleBuild(MeshWorld world)
        {
            bool staticStale = m_ScheduledStatic != world.staticGridRevision;
            bool dynamicStale = m_ScheduledDynamic != world.dynamicGridRevision;
            if (!staticStale && !dynamicStale)
            {
                return m_BuildHandle;
            }

            JobHandle prior = JobHandle.CombineDependencies(m_BuildHandle, m_Readers);
            m_Readers = default;

            JobHandle staticJob = default;
            JobHandle dynamicJob = default;
            if (staticStale)
            {
                staticJob = ScheduleHalf(world, false, m_StaticEntries, m_StaticScratch, m_StaticCells, m_StaticEntities,
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
                    m_StaticBuildCount,
#endif
                    prior);
                m_ScheduledStatic = world.staticGridRevision;
            }
            if (dynamicStale)
            {
                dynamicJob = ScheduleHalf(world, true, m_DynamicEntries, m_DynamicScratch, m_DynamicCells, m_DynamicEntities,
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
                    m_DynamicBuildCount,
#endif
                    prior);
                m_ScheduledDynamic = world.dynamicGridRevision;
            }
            if (staticStale && dynamicStale)
            {
                m_BuildHandle = JobHandle.CombineDependencies(staticJob, dynamicJob);
            }
            else
            {
                m_BuildHandle = staticStale ? staticJob : dynamicJob;
            }
            return m_BuildHandle;
        }

        private JobHandle ScheduleHalf(MeshWorld world, bool dynamic, NativeList<MeshGridEntry> entries, NativeList<MeshGridEntry> scratch,
            NativeList<MeshGridCell> cells, NativeList<int> cellEntities,
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
            NativeArray<int> buildCount,
#endif
            JobHandle dependsOn)
        {
            var job = new MeshBuildGridJob
            {
                dynamic = dynamic,
                entities = world.entities,
                entityGenerations = world.entityGenerations,
                entityToDynamic = world.entityToDynamic,
                dynamicToEntity = world.dynamicToEntity,
                bounds = world.entityBounds,
                entries = entries,
                scratch = scratch,
                cells = cells,
                cellEntities = cellEntities,
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
                buildCount = buildCount,
#endif
            };
            return job.Schedule(dependsOn);
        }

        internal void RetainReader(JobHandle reader)
        {
            m_Readers = m_Readers.IsCompleted ? reader : JobHandle.CombineDependencies(m_Readers, reader);
        }

        /// <summary>
        /// Completes the scheduled build and every retained reader. The build reads the world's entity tables and the readers
        /// read the cell lists, so the world calls this before it writes those tables. The handles reset, so a repeated call
        /// returns at once and a later <see cref="ScheduleBuild"/> of an unchanged grid hands out no dependency.
        /// </summary>
        internal void Complete()
        {
            m_BuildHandle.Complete();
            m_BuildHandle = default;
            m_Readers.Complete();
            m_Readers = default;
        }

        public void Dispose()
        {
            if (m_Disposed)
            {
                return;
            }
            m_Disposed = true;
            Complete();
            m_StaticCells.Dispose();
            m_StaticEntities.Dispose();
            m_DynamicCells.Dispose();
            m_DynamicEntities.Dispose();
            m_StaticEntries.Dispose();
            m_StaticScratch.Dispose();
            m_DynamicEntries.Dispose();
            m_DynamicScratch.Dispose();
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
            m_StaticBuildCount.Dispose();
            m_DynamicBuildCount.Dispose();
#endif
        }
    }
}
