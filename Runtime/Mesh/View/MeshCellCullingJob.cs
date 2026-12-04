using System.Threading;
using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using Unity.Mathematics;
using InfinityTech.Core.Geometry;

namespace InfinityTech.Rendering.MeshPipeline
{
    [BurstCompile]
    internal struct MeshClearCullingArraysJob : IJob
    {
        public NativeArray<uint> viewMask;
        public NativeArray<uint> lodSelection;

        public void Execute()
        {
            for (int i = 0; i < viewMask.Length; ++i)
            {
                viewMask[i] = 0u;
                lodSelection[i] = 0u;
            }
        }
    }

    /// <summary>
    /// Single CPU culling authority over a batch of views (up to 32) sharing one LOD projection. Tests coarse spatial
    /// cells first: cells outside every view return early; cells strictly inside all planes of a view skip entity plane
    /// tests; entities visible to zero views skip LOD evaluation.
    /// </summary>
    [BurstCompile]
    internal unsafe struct MeshCellCullingJob : IJobParallelFor
    {
        public const int MaxBatchViews = 32;
        public const int BatchSize = 8;

        [ReadOnly] public NativeArray<MeshGridCell> cells;
        [ReadOnly] public NativeArray<int> cellEntities;
        [ReadOnly] public NativeArray<MeshEntity> entities;
        [ReadOnly] public NativeArray<MeshElementSet> elementSets;
        [ReadOnly] public NativeArray<BoundingBox> bounds;
        [ReadOnly] public NativeArray<MeshCullingContext> contexts;
        public int contextOffset;
        public int viewCount;
        public MeshLODProjection projection;
        public uint unionLayerMask;
        public ulong unionSceneMask;
        public uint unionRenderingLayerMask;
        public bool allFilterRenderingLayers;
        [NativeDisableParallelForRestriction] public NativeArray<uint> viewMask;
        [NativeDisableParallelForRestriction] public NativeArray<uint> lodSelection;
#if UNITY_EDITOR || DEVELOPMENT_BUILD
        [NativeDisableUnsafePtrRestriction] public int* counters;
#endif

        public void Execute(int cellIndex)
        {
            MeshGridCell cell = cells[cellIndex];
            if ((cell.unionLayerMask & unionLayerMask) == 0u
                || (cell.unionSceneMask & unionSceneMask) == 0ul
                || (allFilterRenderingLayers && (cell.unionRenderingLayerMask & unionRenderingLayerMask) == 0u))
            {
                return;
            }

#if UNITY_EDITOR || DEVELOPMENT_BUILD
            int localLodEvaluations = 0;
            int localPlaneTests = 0;
#endif
            uint insideMask = 0u;
            uint intersectMask = 0u;
            for (int view = 0; view < viewCount; ++view)
            {
                MeshCullingContext context = contexts[contextOffset + view];
                if ((cell.unionLayerMask & context.layerMask) == 0u
                    || (cell.unionSceneMask & context.sceneCullingMask) == 0ul
                    || (context.filterRenderingLayers != 0u && (cell.unionRenderingLayerMask & context.renderingLayerMask) == 0u))
                {
                    continue;
                }
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                localPlaneTests++;
#endif
                int classification = MeshCulling.ClassifyPlanes(context, cell.bounds);
                if (classification < 0)
                {
                    continue;
                }
                uint bit = 1u << view;
                if (classification > 0)
                {
                    insideMask |= bit;
                }
                else
                {
                    intersectMask |= bit;
                }
            }

            uint activeMask = insideMask | intersectMask;
            if (activeMask == 0u)
            {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                if (counters != null && localPlaneTests > 0)
                {
                    Interlocked.Add(ref counters[1], localPlaneTests);
                }
#endif
                return;
            }

            int end = cell.entityStart + cell.entityCount;
            for (int i = cell.entityStart; i < end; ++i)
            {
                int entity = cellEntities[i];
                MeshEntity record = entities[entity];
                MeshEntityDesc desc = record.desc;
                if ((unchecked((uint)desc.layerMask) & unionLayerMask) == 0u
                    || (desc.sceneCullingMask & unionSceneMask) == 0ul
                    || (allFilterRenderingLayers && (desc.renderingLayerMask & unionRenderingLayerMask) == 0u))
                {
                    continue;
                }

                BoundingBox bound = bounds[entity];
                uint mask = 0u;
                uint remaining = activeMask;
                while (remaining != 0u)
                {
                    int view = math.tzcnt(remaining);
                    uint bit = 1u << view;
                    remaining &= remaining - 1u;

                    MeshCullingContext context = contexts[contextOffset + view];
                    if (!MeshCulling.Eligible(desc, context))
                    {
                        continue;
                    }
                    if ((insideMask & bit) != 0u)
                    {
                        mask |= bit;
                        continue;
                    }
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                    localPlaneTests++;
#endif
                    if (!MeshCulling.OutsidePlanes(context, bound))
                    {
                        mask |= bit;
                    }
                }

                if (mask == 0u)
                {
                    continue;
                }
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                localLodEvaluations++;
#endif
                MeshLODSelection.Select(elementSets[record.elementSetIndex].lod, bound, projection, out byte level, out float fade);
                uint packedLod = MeshLODSelection.Pack(level, fade);
                if (packedLod != 0u)
                {
                    viewMask[entity] = mask;
                    lodSelection[entity] = packedLod;
                }
            }

#if UNITY_EDITOR || DEVELOPMENT_BUILD
            if (counters != null)
            {
                if (localLodEvaluations > 0)
                {
                    Interlocked.Add(ref counters[0], localLodEvaluations);
                }
                if (localPlaneTests > 0)
                {
                    Interlocked.Add(ref counters[1], localPlaneTests);
                }
            }
#endif
        }

        static JobHandle ScheduleCells(
            NativeArray<MeshGridCell> cells, NativeArray<int> cellEntities, MeshWorld world,
            NativeArray<MeshCullingContext> contexts, int contextOffset, int viewCount,
            in MeshLODProjection projection, uint unionLayerMask, ulong unionSceneMask, uint unionRenderingLayerMask, bool allFilterRenderingLayers,
            NativeArray<uint> viewMask, NativeArray<uint> lodSelection,
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            int* counters,
#endif
            JobHandle dependsOn)
        {
            return new MeshCellCullingJob
            {
                cells = cells,
                cellEntities = cellEntities,
                entities = world.entities,
                elementSets = world.elementSets,
                bounds = world.entityBounds,
                contexts = contexts,
                contextOffset = contextOffset,
                viewCount = viewCount,
                projection = projection,
                unionLayerMask = unionLayerMask,
                unionSceneMask = unionSceneMask,
                unionRenderingLayerMask = unionRenderingLayerMask,
                allFilterRenderingLayers = allFilterRenderingLayers,
                viewMask = viewMask,
                lodSelection = lodSelection,
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                counters = counters
#endif
            }.Schedule(cells.Length, BatchSize, dependsOn);
        }

        public static JobHandle Schedule(MeshWorld world, NativeArray<MeshCullingContext> contexts, int contextOffset, int viewCount,
            in MeshLODProjection projection, uint unionLayerMask, ulong unionSceneMask, uint unionRenderingLayerMask, bool allFilterRenderingLayers,
            NativeArray<uint> viewMask, NativeArray<uint> lodSelection,
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            int* counters,
#endif
            JobHandle dependsOn = default)
        {
            if (viewMask.Length == 0)
            {
                return dependsOn;
            }
            world.grid.EnsureUpdated(world);
            JobHandle handle = new MeshClearCullingArraysJob
            {
                viewMask = viewMask,
                lodSelection = lodSelection
            }.Schedule(dependsOn);

            NativeArray<MeshGridCell> staticCells = world.grid.staticCells;
            if (staticCells.Length > 0)
            {
                handle = ScheduleCells(staticCells, world.grid.staticEntities, world, contexts, contextOffset, viewCount,
                    projection, unionLayerMask, unionSceneMask, unionRenderingLayerMask, allFilterRenderingLayers,
                    viewMask, lodSelection,
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                    counters,
#endif
                    handle);
            }

            NativeArray<MeshGridCell> dynamicCells = world.grid.dynamicCells;
            if (dynamicCells.Length > 0)
            {
                handle = ScheduleCells(dynamicCells, world.grid.dynamicEntities, world, contexts, contextOffset, viewCount,
                    projection, unionLayerMask, unionSceneMask, unionRenderingLayerMask, allFilterRenderingLayers,
                    viewMask, lodSelection,
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                    counters,
#endif
                    handle);
            }

            return handle;
        }
    }
}
