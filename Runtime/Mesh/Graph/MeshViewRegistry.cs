using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine.Rendering;
using InfinityTech.Rendering.GPUResource;
using InfinityTech.Rendering.RenderGraph;

namespace InfinityTech.Rendering.MeshPipeline
{
    /// <summary>
    /// A culled mesh view of one graph, the mesh counterpart of <c>CullingResults</c>. The registry reference binds it to one
    /// builder; the generation binds it to one graph lifetime (P2).
    /// </summary>
    internal readonly struct RGMeshViewHandle
    {
        internal readonly MeshViewRegistry registry;
        internal readonly int index;
        internal readonly int generation;

        internal RGMeshViewHandle(MeshViewRegistry registry, int index, int generation)
        {
            this.registry = registry;
            this.index = index;
            this.generation = generation;
        }
    }

    /// <summary>
    /// Logical draw-list handle: one view and one pass. Not an ERGResourceType; it lives in the mesh graph extension's
    /// registry. The registry reference binds it to one builder; the generation binds it to one graph lifetime.
    /// </summary>
    public readonly struct RGMeshDrawListHandle
    {
        internal readonly MeshViewRegistry registry;
        internal readonly int index;
        internal readonly int generation;

        internal RGMeshDrawListHandle(MeshViewRegistry registry, int index, int generation)
        {
            this.registry = registry;
            this.index = index;
            this.generation = generation;
        }

        /// <summary>Registry-only validity. Generation and index are checked by UseMeshDrawList and SubmitMeshDrawList.</summary>
        public bool IsValid => registry != null;

        public static RGMeshDrawListHandle InvalidHandle => default;
    }

    internal enum EMeshDrawListState : byte
    {
        Recorded = 0,
        Live = 1,
        Scheduled = 2,
        Released = 3,
        Empty = 4
    }

    /// <summary>
    /// One view: a frustum base view (member of a <see cref="MeshViewBatch"/>), an occluded view refining a base view
    /// against a <see cref="MeshOccluder"/>, or a remainder view derived from a history occluded view and a current
    /// occluded view.
    /// </summary>
    internal struct MeshViewRecord
    {
        public int generation;
        public MeshCullingContext cullingContext;
        public MeshMotionBinding motion;
        public MeshOccluder occluder;
        public EMeshDrawBackendPolicy requestedBackend;
        // Frustum base view: batch index and bit offset [0..31], or -1 for derived views.
        public int batchIndex;
        public int localViewIndex;
        // Occluded view: base view index, or -1.
        public int baseView;
        // Remainder view: history occluded view it draws the rest of, or -1.
        public int drawnView;
        // Remainder view: current occluded view whose visibility decides that rest, or -1.
        public int currentView;
        // History occluded view's remainder view, or -1.
        public int remainderView;
        // Occluded view GPU producer state: null/invalid until first nonempty GPU list on this view or its remainder.
        public bool occlusionRecorded;
        public RGBufferHandle occludedMaskHandle;
        public int entityCount;
    }

    /// <summary>
    /// Up to 32 frustum base views sharing one <see cref="MeshLODProjection"/>, evaluated once over entities by the single
    /// CPU culling authority and uploaded once if any view has a GPU list.
    /// </summary>
    internal struct MeshViewBatch
    {
        public int viewStart;
        public int viewCount;
        public MeshLODProjection lodProjection;
        public uint unionLayerMask;
        public ulong unionSceneMask;
        public uint unionRenderingLayerMask;
        public bool allFilterRenderingLayers;
        public int contextOffset;
        // CPU culling results, scheduled once per batch when any live list reads any view in this batch.
        public NativeArray<uint> cpuViewMask;
        public NativeArray<uint> cpuLodSelection;
        public JobHandle cullingJob;
        public bool cullingScheduled;
        // GPU batch upload, declared once when the first nonempty GPU list reads any view in this batch.
        public MeshGPUViewBatchPayload gpuPayload;
        public RGBufferHandle viewMaskHandle;
        public RGBufferHandle lodSelectionHandle;
        public int gpuEntityCount;
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
        public NativeList<int> diagnosticCounters;
        public bool statsRecorded;
#endif
    }

    /// <summary>Graph handles every consumer of a list reads: the frozen tables and the producer's outputs.</summary>
    internal struct MeshDrawListReads
    {
        public RGBufferHandle matricesHandle, generationsHandle, layersHandle, previousMatricesHandle, previousGenerationsHandle;
        public bool hasPrevious;
        public RGBufferHandle[] producerOutputsHandle;
    }

    internal struct MeshDrawListRecord
    {
        public int generation;
        public MeshPassCache cache;
        public EMeshDrawBackendPolicy backend;
        public MeshWorldGPUTables tables;
        public EMeshDrawListState state;
        public List<int> consumerPassIndices;
        // The pass cache revision the list was recorded against; execution rejects any other.
        public uint cacheRevision;
        public MeshDrawListReads reads;
        // CPU direct
        public MeshDrawListBuild build;
        public BufferHandle cpuInstancesHandle;
        public BufferHandle cpuFadesHandle;
        // GPU indirect
        public MeshGPUDrawPayload payload;
    }

    /// <summary>
    /// Counts recorded in <see cref="MeshViewRegistry"/> at scope entry so an aborted scope can roll back cleanly
    /// without invalidating earlier scopes' views, batches, or draw lists.
    /// </summary>
    internal readonly struct MeshScopeCheckpoint
    {
        internal readonly int batchStart;
        internal readonly int viewStart;
        internal readonly int listStart;
        internal readonly int contextStart;
        internal readonly int scheduledStart;

        internal MeshScopeCheckpoint(int batchStart, int viewStart, int listStart, int contextStart, int scheduledStart = 0)
        {
            this.batchStart = batchStart;
            this.viewStart = viewStart;
            this.listStart = listStart;
            this.contextStart = contextStart;
            this.scheduledStart = scheduledStart;
        }
    }

    /// <summary>
    /// Per-graph mesh state of one builder: multi-view batches, culled/occluded/remainder views, draw lists, pooled CPU
    /// visibility/LOD buffers and scheduled transform versions. <see cref="ReleaseAll"/> empties it when the graph is dropped
    /// and advances generation so stale handles are rejected.
    /// </summary>
    internal sealed class MeshViewRegistry : IDisposable
    {
        private readonly MeshWorld m_World;
        private readonly List<MeshViewBatch> m_Batches = new List<MeshViewBatch>(8);
        private readonly List<MeshViewRecord> m_Views = new List<MeshViewRecord>(32);
        private readonly List<MeshDrawListRecord> m_Lists = new List<MeshDrawListRecord>(64);
        private readonly List<int2> m_ListKeys = new List<int2>(64);
        private readonly Stack<List<int>> m_ConsumerLists = new Stack<List<int>>();
        private readonly HashSet<MeshTransformVersion> m_ScheduledVersions = new HashSet<MeshTransformVersion>();
        private readonly List<MeshTransformVersion> m_ScheduledVersionOrder = new List<MeshTransformVersion>(8);
        private readonly List<MeshScopeCheckpoint> m_ScopeCheckpoints = new List<MeshScopeCheckpoint>(8);
        // Pooled CPU batch arrays handed out in schedule order and taken back by count in ReleaseAll (R17).
        private NativeList<MeshCullingContext> m_BatchContexts;
        private readonly List<NativeList<uint>> m_BatchViewMasks = new List<NativeList<uint>>(8);
        private readonly List<NativeList<uint>> m_BatchLodSelections = new List<NativeList<uint>>(8);
        private int m_BatchBufferCount;
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
        private readonly List<NativeList<int>> m_BatchCounters = new List<NativeList<int>>(8);
#endif
        private int m_GraphGeneration = 1;
        private int m_NextHandleGeneration = 1;

        private int NextHandleGeneration()
        {
            unchecked
            {
                if (++m_NextHandleGeneration == 0)
                {
                    m_NextHandleGeneration = 1;
                }
            }
            return m_NextHandleGeneration;
        }

        internal MeshViewRegistry(MeshWorld world)
        {
            m_World = world;
            m_BatchContexts = new NativeList<MeshCullingContext>(64, Allocator.Persistent);
        }

        internal int batchCount => m_Batches.Count;
        internal int viewCount => m_Views.Count;
        internal int listCount => m_Lists.Count;
        internal int graphGeneration => m_GraphGeneration;
        internal HashSet<MeshTransformVersion> scheduledVersions => m_ScheduledVersions;
        internal List<MeshTransformVersion> scheduledVersionOrder => m_ScheduledVersionOrder;

        internal bool IsLive(in RGMeshViewHandle viewHandle)
            => viewHandle.registry == this && (uint)viewHandle.index < (uint)m_Views.Count && m_Views[viewHandle.index].generation == viewHandle.generation;

        internal bool IsLive(in RGMeshDrawListHandle drawsHandle)
            => drawsHandle.registry == this && (uint)drawsHandle.index < (uint)m_Lists.Count && m_Lists[drawsHandle.index].generation == drawsHandle.generation;

        internal MeshDrawListRecord GetListCopy(int index) => m_Lists[index];
        internal MeshViewRecord GetViewCopy(int index) => m_Views[index];
        internal MeshViewBatch GetBatchCopy(int index) => m_Batches[index];

        /// <summary>The view a list draws.</summary>
        internal int ViewOfList(int index) => m_ListKeys[index].x;

        /// <summary>Index of the frustum base view for any view (self for base, baseView for occluded, currentView's baseView for remainder).</summary>
        internal int RootBaseView(int viewIndex)
        {
            MeshViewRecord view = m_Views[viewIndex];
            if (view.batchIndex >= 0)
            {
                return viewIndex;
            }
            if (view.baseView >= 0)
            {
                return view.baseView;
            }
            return m_Views[view.currentView].baseView;
        }

        internal MeshViewRecord RequireView(in RGMeshViewHandle viewHandle)
        {
            if (!IsLive(viewHandle))
            {
                throw new InvalidOperationException("The mesh view belongs to another builder or an earlier graph.");
            }
            return m_Views[viewHandle.index];
        }

        /// <summary>
        /// Records a span of frustum/mask/LOD views grouped into CPU evaluation batches of up to 32 views sharing an
        /// <see cref="MeshLODProjection"/>.
        /// </summary>
        internal void CullViews(ReadOnlySpan<MeshViewDesc> views, Span<RGMeshViewHandle> results)
        {
            if (views.Length != results.Length)
            {
                throw new ArgumentException("views and results must have the same length.", nameof(results));
            }
            if (views.Length == 0)
            {
                return;
            }

            int cursor = 0;
            while (cursor < views.Length)
            {
                MeshLODProjection projection = views[cursor].cullingContext.ReadLODProjection();
                int chunkEnd = cursor;
                uint unionLayer = 0u;
                ulong unionScene = 0ul;
                uint unionRendering = 0u;
                bool allFilterRendering = true;

                while (chunkEnd < views.Length && chunkEnd - cursor < MeshCellCullingJob.MaxBatchViews)
                {
                    MeshCullingContext ctx = views[chunkEnd].cullingContext;
                    if (!ctx.ReadLODProjection().Equals(projection))
                    {
                        break;
                    }
                    unionLayer |= ctx.layerMask;
                    unionScene |= ctx.sceneCullingMask;
                    if (ctx.filterRenderingLayers != 0u)
                    {
                        unionRendering |= ctx.renderingLayerMask;
                    }
                    else
                    {
                        allFilterRendering = false;
                    }
                    chunkEnd++;
                }

                int count = chunkEnd - cursor;
                int batchIndex = m_Batches.Count;
                int viewStart = m_Views.Count;
                int contextOffset = m_BatchContexts.Length;

                for (int i = 0; i < count; ++i)
                {
                    MeshViewDesc desc = views[cursor + i];
                    m_BatchContexts.Add(desc.cullingContext);
                    int viewIndex = m_Views.Count;
                    int viewGeneration = NextHandleGeneration();
                    m_Views.Add(new MeshViewRecord
                    {
                        generation = viewGeneration,
                        cullingContext = desc.cullingContext,
                        motion = desc.motion,
                        requestedBackend = desc.requestedBackend,
                        batchIndex = batchIndex,
                        localViewIndex = i,
                        baseView = -1,
                        drawnView = -1,
                        currentView = -1,
                        remainderView = -1
                    });
                    results[cursor + i] = new RGMeshViewHandle(this, viewIndex, viewGeneration);
                }

                m_Batches.Add(new MeshViewBatch
                {
                    viewStart = viewStart,
                    viewCount = count,
                    lodProjection = projection,
                    unionLayerMask = unionLayer,
                    unionSceneMask = unionScene,
                    unionRenderingLayerMask = unionRendering,
                    allFilterRenderingLayers = allFilterRendering,
                    contextOffset = contextOffset
                });

                cursor = chunkEnd;
            }
        }

        /// <summary>Records an occluded view refining a base view against <paramref name="occluder"/>.</summary>
        internal RGMeshViewHandle CullOccluded(in RGMeshViewHandle baseViewHandle, in MeshOccluder occluder)
        {
            MeshViewRecord baseView = RequireView(baseViewHandle);
            if (baseView.batchIndex < 0)
            {
                throw new InvalidOperationException("An occluded view must refine a frustum base view created by CullMeshViews.");
            }
            if (!occluder.isValid)
            {
                throw new InvalidOperationException("An occluded view requires a valid Hi-Z occluder.");
            }
            if (occluder.history && baseView.motion.previous == null)
            {
                throw new InvalidOperationException("A history occluder needs the view's accepted transform version.");
            }
            int index = m_Views.Count;
            int generation = NextHandleGeneration();
            m_Views.Add(new MeshViewRecord
            {
                generation = generation,
                cullingContext = baseView.cullingContext,
                motion = baseView.motion,
                occluder = occluder,
                requestedBackend = baseView.requestedBackend,
                batchIndex = -1,
                localViewIndex = -1,
                baseView = baseViewHandle.index,
                drawnView = -1,
                currentView = -1,
                remainderView = -1
            });
            return new RGMeshViewHandle(this, index, generation);
        }

        /// <summary>
        /// Records the view that draws what the lists of a history occluded view left: the entities the history view saw
        /// nothing of and the current occluded view sees, with the same culling context and motion.
        /// </summary>
        internal RGMeshViewHandle CullRemainder(in RGMeshViewHandle drawnViewHandle, in RGMeshViewHandle currentViewHandle)
        {
            MeshViewRecord drawn = RequireView(drawnViewHandle);
            MeshViewRecord current = RequireView(currentViewHandle);
            if (!drawn.occluder.history)
            {
                throw new InvalidOperationException("A remainder view draws what a view culled against the previous frame's pyramid left; this view has no history occluder.");
            }
            if (drawn.remainderView >= 0)
            {
                throw new InvalidOperationException("This history view already has a remainder view.");
            }
            if (current.drawnView >= 0 || !current.occluder.isValid || current.occluder.history)
            {
                throw new InvalidOperationException("A remainder view derives from a current view culled against a newer occluder than the previous frame's pyramid.");
            }
            if (!SameCullingContext(drawn.cullingContext, current.cullingContext))
            {
                throw new InvalidOperationException("A remainder view derives from a history view and a current view of the same culling context.");
            }
            if (drawn.motion.current != current.motion.current || drawn.motion.previous != current.motion.previous)
            {
                throw new InvalidOperationException("A remainder view derives from a history view and a current view of the same mesh motion.");
            }
            int index = m_Views.Count;
            int generation = NextHandleGeneration();
            m_Views.Add(new MeshViewRecord
            {
                generation = generation,
                cullingContext = drawn.cullingContext,
                motion = drawn.motion,
                requestedBackend = drawn.requestedBackend,
                batchIndex = -1,
                localViewIndex = -1,
                baseView = -1,
                drawnView = drawnViewHandle.index,
                currentView = currentViewHandle.index,
                remainderView = -1
            });
            drawn.remainderView = index;
            m_Views[drawnViewHandle.index] = drawn;
            return new RGMeshViewHandle(this, index, generation);
        }

        private static unsafe bool SameCullingContext(MeshCullingContext a, MeshCullingContext b)
            => UnsafeUtility.MemCmp(&a, &b, UnsafeUtility.SizeOf<MeshCullingContext>()) == 0;

        internal int FindList(int view, MeshPassId pass)
        {
            for (int i = 0; i < m_ListKeys.Count; ++i)
            {
                if (m_ListKeys[i].x == view && m_ListKeys[i].y == pass.index)
                {
                    return i;
                }
            }
            return -1;
        }

        internal RGMeshDrawListHandle CreateList(int view, MeshPassId pass, MeshPassCache cache, EMeshDrawBackendPolicy backend, bool empty)
        {
            MeshWorldGPUTables tables = m_World.gpu.Snapshot();
            if (!tables.isValid)
            {
                throw new InvalidOperationException("Draw lists require uploaded MeshWorld residency.");
            }
            bool gpu = backend == EMeshDrawBackendPolicy.GPUIndirect;
            if (gpu && !empty && cache.elementToCommandBufferHandle.buffer == null)
            {
                throw new InvalidOperationException($"Mesh pass '{cache.desc.lightMode}' has no uploaded element-to-command table.");
            }
            tables.version.Retain();
            int index = m_Lists.Count;
            int generation = NextHandleGeneration();
            m_ListKeys.Add(new int2(view, pass.index));
            m_Lists.Add(new MeshDrawListRecord
            {
                generation = generation,
                cache = cache,
                backend = backend,
                tables = tables,
                state = empty ? EMeshDrawListState.Empty : EMeshDrawListState.Recorded,
                consumerPassIndices = m_ConsumerLists.Count > 0 ? m_ConsumerLists.Pop() : new List<int>(4),
                cacheRevision = cache.revision
            });
            if (!empty)
            {
                MeshDrawListRecord record = m_Lists[index];
                if (gpu)
                {
                    record.payload = m_World.gpuBackend.RentPayload(cache.commandHighWater, cache.maxInstanceCount, cache.maxFadingInstanceCount);
                }
                else
                {
                    m_World.cpuBackend.AllocateInstances(cache.maxInstanceCount, cache.maxFadingInstanceCount, out record.cpuInstancesHandle, out record.cpuFadesHandle);
                }
                m_Lists[index] = record;
            }
            return new RGMeshDrawListHandle(this, index, generation);
        }

        internal void SetReads(int index, in MeshDrawListReads reads)
        {
            MeshDrawListRecord record = m_Lists[index];
            record.reads = reads;
            m_Lists[index] = record;
        }

        internal void SetProducerOutputs(int index, RGBufferHandle[] outputsHandle)
        {
            MeshDrawListRecord record = m_Lists[index];
            record.reads.producerOutputsHandle = outputsHandle;
            m_Lists[index] = record;
        }

        internal void SetBatchUpload(int batchIndex, MeshGPUViewBatchPayload payload, RGBufferHandle viewMaskHandle, RGBufferHandle lodSelectionHandle, int entityCount)
        {
            MeshViewBatch batch = m_Batches[batchIndex];
            batch.gpuPayload = payload;
            batch.viewMaskHandle = viewMaskHandle;
            batch.lodSelectionHandle = lodSelectionHandle;
            batch.gpuEntityCount = entityCount;
            m_Batches[batchIndex] = batch;
        }

        internal void SetViewOcclusion(int viewIndex, RGBufferHandle occludedMaskHandle, int entityCount)
        {
            MeshViewRecord view = m_Views[viewIndex];
            view.occlusionRecorded = true;
            view.occludedMaskHandle = occludedMaskHandle;
            view.entityCount = entityCount;
            m_Views[viewIndex] = view;
        }

        internal void ClearConsumers()
        {
            for (int i = 0; i < m_Lists.Count; ++i)
            {
                MeshDrawListRecord record = m_Lists[i];
                record.consumerPassIndices.Clear();
                if (record.state != EMeshDrawListState.Released && record.state != EMeshDrawListState.Empty)
                {
                    record.state = EMeshDrawListState.Recorded;
                }
                m_Lists[i] = record;
            }
        }

        internal void MarkLiveConsumer(int drawListIndex, int passIndex)
        {
            MeshDrawListRecord record = m_Lists[drawListIndex];
            record.consumerPassIndices.Add(passIndex);
            if (record.state == EMeshDrawListState.Recorded)
            {
                record.state = EMeshDrawListState.Live;
            }
            m_Lists[drawListIndex] = record;
        }

        /// <summary>
        /// Releases lists without a live consumer without producing anything, schedules CPU multi-view culling once per
        /// batch read by any live CPU or GPU list, then schedules each live CPU list's build depending on its batch job.
        /// </summary>
        internal void PrepareLive()
        {
            for (int i = 0; i < m_Lists.Count; ++i)
            {
                MeshDrawListRecord record = m_Lists[i];
                if (record.state == EMeshDrawListState.Empty)
                {
                    continue;
                }
                if (record.state != EMeshDrawListState.Live)
                {
                    record.state = EMeshDrawListState.Released;
                    m_Lists[i] = record;
                    continue;
                }
                RequireUnchanged(record);
                int viewIndex = ViewOfList(i);
                MeshViewRecord view = m_Views[viewIndex];
                if (view.drawnView >= 0)
                {
                    int drawnBase = m_Views[view.drawnView].baseView;
                    EnsureBatchScheduled(m_Views[drawnBase].batchIndex);
                }
                int baseViewIndex = RootBaseView(viewIndex);
                EnsureBatchScheduled(m_Views[baseViewIndex].batchIndex);
            }

            for (int i = 0; i < m_Lists.Count; ++i)
            {
                MeshDrawListRecord record = m_Lists[i];
                if (record.state != EMeshDrawListState.Live)
                {
                    continue;
                }
                if (!record.build.isCreated)
                {
                    int viewIndex = ViewOfList(i);
                    MeshViewRecord baseView = m_Views[RootBaseView(viewIndex)];
                    MeshViewBatch batch = m_Batches[baseView.batchIndex];
                    uint viewBit = 1u << baseView.localViewIndex;
                    using (record.cache.scheduleMarker.Auto())
                    {
                        if (record.backend == EMeshDrawBackendPolicy.GPUIndirect)
                        {
                            record.build = MeshDrawListBuild.ScheduleStateGPU(record.cache, m_World, batch.cpuViewMask, batch.cpuLodSelection,
                                viewBit, batch.cullingJob);
                        }
                        else
                        {
                            record.build = MeshDrawListBuild.ScheduleCPU(record.cache, m_World, batch.cpuViewMask, batch.cpuLodSelection,
                                viewBit, m_Views[viewIndex].cullingContext.lodOrigin, batch.cullingJob);
                        }
                    }
                }
                record.state = EMeshDrawListState.Scheduled;
                m_Lists[i] = record;
            }
            JobHandle.ScheduleBatchedJobs();
        }

        private void EnsureBatchScheduled(int batchIndex)
        {
            MeshViewBatch batch = m_Batches[batchIndex];
            if (batch.cullingScheduled)
            {
                return;
            }
            ScheduleBatchCulling(batchIndex);
        }

        private unsafe void ScheduleBatchCulling(int batchIndex)
        {
            using (MeshCpuMarkers.s_ScheduleViewCulling.Auto())
            {
                MeshViewBatch batch = m_Batches[batchIndex];
                RentBatchCPUArrays(m_World.entityHighWater, out batch.cpuViewMask, out batch.cpuLodSelection
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
                    , out batch.diagnosticCounters
#endif
                );
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
                batch.diagnosticCounters[0] = 0;
                batch.diagnosticCounters[1] = 0;
                int* counterPtr = (int*)batch.diagnosticCounters.GetUnsafePtr();
#endif
                batch.cullingJob = MeshCellCullingJob.Schedule(
                    m_World,
                    m_BatchContexts.AsArray(),
                    batch.contextOffset,
                    batch.viewCount,
                    batch.lodProjection,
                    batch.unionLayerMask,
                    batch.unionSceneMask,
                    batch.unionRenderingLayerMask,
                    batch.allFilterRenderingLayers,
                    batch.cpuViewMask,
                    batch.cpuLodSelection,
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
                    counterPtr,
#endif
                    default);
                batch.cullingScheduled = true;
                m_Batches[batchIndex] = batch;
                m_World.stats.viewCullingJobs++;
            }
        }

        private void RentBatchCPUArrays(int entityCount, out NativeArray<uint> viewMask, out NativeArray<uint> lodSelection
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
            , out NativeList<int> counters
#endif
        )
        {
            if (m_BatchBufferCount == m_BatchViewMasks.Count)
            {
                m_BatchViewMasks.Add(new NativeList<uint>(math.max(1, entityCount), Allocator.Persistent));
                m_BatchLodSelections.Add(new NativeList<uint>(math.max(1, entityCount), Allocator.Persistent));
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
                var counter = new NativeList<int>(2, Allocator.Persistent);
                counter.Resize(2, NativeArrayOptions.ClearMemory);
                m_BatchCounters.Add(counter);
#endif
            }
            int slot = m_BatchBufferCount++;
            NativeList<uint> masks = m_BatchViewMasks[slot];
            NativeList<uint> lods = m_BatchLodSelections[slot];
            masks.Resize(entityCount, NativeArrayOptions.UninitializedMemory);
            lods.Resize(entityCount, NativeArrayOptions.UninitializedMemory);
            viewMask = masks.AsArray();
            lodSelection = lods.AsArray();
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
            counters = m_BatchCounters[slot];
#endif
        }

        internal void CompleteBatchCulling(int batchIndex)
        {
            MeshViewBatch batch = m_Batches[batchIndex];
            if (!batch.cullingScheduled)
            {
                return;
            }
            batch.cullingJob.Complete();
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
            if (!batch.statsRecorded && batch.diagnosticCounters.IsCreated)
            {
                int lods = batch.diagnosticCounters[0];
                int planes = batch.diagnosticCounters[1];
                m_World.stats.lodEvaluations += lods;
                m_World.stats.planeTests += planes;
                if (batch.allFilterRenderingLayers)
                {
                    m_World.stats.lightPlaneTests += planes;
                }
                batch.statsRecorded = true;
                m_Batches[batchIndex] = batch;
            }
#endif
        }

        private void RequireUnchanged(in MeshDrawListRecord record)
        {
            if (record.cache.revision != record.cacheRevision)
            {
                throw new InvalidOperationException("A pass cache changed between draw-list record and execution.");
            }
        }

        internal void UploadBatch(int batchIndex, CommandBuffer commands)
        {
            CompleteBatchCulling(batchIndex);
            MeshViewBatch batch = m_Batches[batchIndex];
            if (batch.gpuEntityCount > batch.cpuViewMask.Length || batch.gpuEntityCount > batch.cpuLodSelection.Length)
            {
                throw new InvalidOperationException(
                    $"Mesh view batch {batchIndex} uploads {batch.gpuEntityCount} entities into masks of {batch.cpuViewMask.Length} and LOD selections of {batch.cpuLodSelection.Length}.");
            }
            m_World.gpuBackend.UploadViewBatch(commands, batch.gpuPayload, batch.cpuViewMask, batch.cpuLodSelection, batch.gpuEntityCount, m_World.stats);
        }

        internal void Upload(int index, in RGTransferEncoder encoder)
        {
            MeshDrawListRecord record = m_Lists[index];
            RequireUnchanged(record);
            ProfilingSampler consumer = record.cache.passSampler;
            using (encoder.Profile(consumer))
            {
                m_World.cpuBackend.Upload(encoder.m_Core.commands, record.cache, ref record.build, record.cpuInstancesHandle, record.cpuFadesHandle);
            }
            int baseView = RootBaseView(ViewOfList(index));
            CompleteBatchCulling(m_Views[baseView].batchIndex);
            m_Lists[index] = record;
        }

        internal void ProduceOccludedView(int view, in RGComputeEncoder encoder, in MeshCullInputs inputs, RGBufferHandle occludedMaskHandle,
            in MeshOccluderInputs occluder)
        {
            MeshViewRecord record = m_Views[view];
            MeshViewRecord baseView = m_Views[record.baseView];
            MeshViewBatch batch = m_Batches[baseView.batchIndex];
            m_World.gpuBackend.ProduceOccludedView(encoder, record.entityCount, 1u << baseView.localViewIndex, batch.viewMaskHandle,
                inputs, occludedMaskHandle, occluder, m_World.stats);
        }

        internal void ProduceDrawList(int index, in RGComputeEncoder encoder, RGBufferHandle viewMaskHandle, RGBufferHandle viewLodHandle,
            uint viewBitMask, RGBufferHandle drawnHandle)
        {
            MeshDrawListRecord record = m_Lists[index];
            RequireUnchanged(record);
            ProfilingSampler consumer = record.cache.passSampler;
            using (encoder.Group(consumer))
            {
                m_World.gpuBackend.ProduceDrawList(encoder, record.payload, record.cache, ref record.build, record.tables,
                    viewMaskHandle, viewLodHandle, viewBitMask, drawnHandle, m_World.stats);
            }
            int baseView = RootBaseView(ViewOfList(index));
            CompleteBatchCulling(m_Views[baseView].batchIndex);
            m_Lists[index] = record;
        }

        internal void SubmitMeshDrawList(CommandBuffer commands, RGProfiles profiles, in RGMeshDrawListHandle drawsHandle)
        {
            if (!IsLive(drawsHandle))
            {
                throw new InvalidOperationException("SubmitMeshDrawList received a draw list of another builder or an earlier graph.");
            }
            MeshDrawListRecord record = m_Lists[drawsHandle.index];
            if (record.state != EMeshDrawListState.Scheduled && record.state != EMeshDrawListState.Empty)
            {
                throw new InvalidOperationException("SubmitMeshDrawList received a draw list that its pass did not declare with UseMeshDrawList.");
            }
            RequireUnchanged(record);
            int viewIndex = ViewOfList(drawsHandle.index);
            if (record.state == EMeshDrawListState.Empty)
            {
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
                m_World.stats.RecordDrawList(record.cache.desc.token, record.backend == EMeshDrawBackendPolicy.GPUIndirect ? "GPUIndirect" : "CPUDirect", viewIndex, 0, 0, 0L, 0L, 0L);
#endif
                return;
            }
            MeshMotionBinding motion = m_Views[viewIndex].motion;
            if (record.backend == EMeshDrawBackendPolicy.GPUIndirect)
            {
                m_World.gpuBackend.SubmitMeshDrawList(commands, profiles, record.payload, record.cache, record.build, record.tables, motion, viewIndex, m_World.stats);
            }
            else
            {
                m_World.cpuBackend.SubmitMeshDrawList(commands, profiles, record.cache, record.build, record.cpuInstancesHandle, record.cpuFadesHandle, record.tables, motion, viewIndex, m_World.stats);
            }
        }

        internal MeshScopeCheckpoint CaptureScopeCheckpoint()
            => new MeshScopeCheckpoint(m_Batches.Count, m_Views.Count, m_Lists.Count, m_BatchContexts.Length, m_ScheduledVersionOrder.Count);

        internal int CaptureExtensionCheckpoint()
        {
            m_ScopeCheckpoints.Add(CaptureScopeCheckpoint());
            return m_ScopeCheckpoints.Count;
        }

        internal void TruncateExtensionCheckpoint(int checkpoint)
        {
            if (checkpoint < 0 || checkpoint > m_ScopeCheckpoints.Count)
            {
                throw new ArgumentOutOfRangeException(nameof(checkpoint), checkpoint, $"Mesh scope checkpoint {checkpoint} is outside [0, {m_ScopeCheckpoints.Count}].");
            }
            MeshScopeCheckpoint target;
            if (checkpoint == 0)
            {
                target = new MeshScopeCheckpoint(0, 0, 0, 0, 0);
                m_ScopeCheckpoints.Clear();
            }
            else
            {
                target = m_ScopeCheckpoints[checkpoint - 1];
                m_ScopeCheckpoints.RemoveRange(checkpoint - 1, m_ScopeCheckpoints.Count - (checkpoint - 1));
            }
            TruncateScope(in target);
        }

        /// <summary>
        /// Rolls back batches, views, draw lists, batch culling contexts, and scheduled transform versions appended after
        /// <paramref name="checkpoint"/>. Earlier scopes' handles stay live because <see cref="m_GraphGeneration"/> is preserved;
        /// truncated indices fail <see cref="IsLive(in RGMeshViewHandle)"/> and <see cref="IsLive(in RGMeshDrawListHandle)"/>.
        /// </summary>
        internal void TruncateScope(in MeshScopeCheckpoint checkpoint)
        {
            if ((uint)checkpoint.batchStart > (uint)m_Batches.Count
                || (uint)checkpoint.viewStart > (uint)m_Views.Count
                || (uint)checkpoint.listStart > (uint)m_Lists.Count
                || (uint)checkpoint.contextStart > (uint)m_BatchContexts.Length
                || (uint)checkpoint.scheduledStart > (uint)m_ScheduledVersionOrder.Count)
            {
                throw new ArgumentOutOfRangeException(nameof(checkpoint), "Mesh scope checkpoint exceeds current registry counts.");
            }
            for (int i = m_ScheduledVersionOrder.Count - 1; i >= checkpoint.scheduledStart; --i)
            {
                MeshTransformVersion version = m_ScheduledVersionOrder[i];
                m_ScheduledVersions.Remove(version);
                if (version.count == 0 && !version.submitted)
                {
                    version.queued = false;
                }
            }
            if (m_ScheduledVersionOrder.Count > checkpoint.scheduledStart)
            {
                m_ScheduledVersionOrder.RemoveRange(checkpoint.scheduledStart, m_ScheduledVersionOrder.Count - checkpoint.scheduledStart);
            }
            ReleaseFrom(checkpoint.batchStart, checkpoint.listStart, checkpoint.viewStart, checkpoint.contextStart);
        }

        internal void ReleaseAll()
        {
            Exception failure = null;
            try
            {
                ReleaseFrom(0, 0, 0, 0);
            }
            catch (Exception error)
            {
                failure = error;
            }
            m_BatchBufferCount = 0;
            m_ScheduledVersions.Clear();
            m_ScheduledVersionOrder.Clear();
            m_ScopeCheckpoints.Clear();
            unchecked
            {
                ++m_GraphGeneration;
            }
            if (failure != null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
            }
        }

        private void ReleaseFrom(int batchStart, int listStart, int viewStart, int contextStart)
        {
            List<Exception> failures = null;
            for (int i = m_Batches.Count - 1; i >= batchStart; --i)
            {
                try
                {
                    CompleteBatchCulling(i);
                }
                catch (Exception error)
                {
                    (failures ??= new List<Exception>()).Add(error);
                }
                try
                {
                    m_World.gpuBackend.RetireViewBatchPayload(m_Batches[i].gpuPayload);
                }
                catch (Exception error)
                {
                    (failures ??= new List<Exception>()).Add(error);
                }
            }
            for (int i = m_Lists.Count - 1; i >= listStart; --i)
            {
                MeshDrawListRecord record = m_Lists[i];
                try
                {
                    record.build.Dispose();
                    m_World.gpuBackend.RetirePayload(record.payload);
                    m_World.cpuBackend.Retire(record.cpuInstancesHandle);
                    m_World.cpuBackend.Retire(record.cpuFadesHandle);
                    record.tables.version?.Release();
                }
                catch (Exception error)
                {
                    (failures ??= new List<Exception>()).Add(error);
                }
                record.consumerPassIndices.Clear();
                m_ConsumerLists.Push(record.consumerPassIndices);
            }
            for (int i = 0; i < viewStart; ++i)
            {
                MeshViewRecord view = m_Views[i];
                if (view.remainderView >= viewStart)
                {
                    view.remainderView = -1;
                    m_Views[i] = view;
                }
            }
            if (m_Batches.Count > batchStart)
            {
                m_Batches.RemoveRange(batchStart, m_Batches.Count - batchStart);
            }
            if (m_Lists.Count > listStart)
            {
                m_Lists.RemoveRange(listStart, m_Lists.Count - listStart);
                m_ListKeys.RemoveRange(listStart, m_ListKeys.Count - listStart);
            }
            if (m_Views.Count > viewStart)
            {
                m_Views.RemoveRange(viewStart, m_Views.Count - viewStart);
            }
            if (m_BatchContexts.Length > contextStart)
            {
                m_BatchContexts.ResizeUninitialized(contextStart);
            }
            if (failures == null)
            {
                return;
            }
            if (failures.Count == 1)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failures[0]).Throw();
            }
            throw new AggregateException(failures);
        }

        public void Dispose()
        {
            for (int i = 0; i < m_Batches.Count; ++i)
            {
                m_Batches[i].cullingJob.Complete();
            }
            for (int i = 0; i < m_Lists.Count; ++i)
            {
                m_Lists[i].build.job.Complete();
            }
            if (m_BatchContexts.IsCreated)
            {
                m_BatchContexts.Dispose();
            }
            foreach (NativeList<uint> masks in m_BatchViewMasks)
            {
                masks.Dispose();
            }
            foreach (NativeList<uint> lods in m_BatchLodSelections)
            {
                lods.Dispose();
            }
            m_BatchViewMasks.Clear();
            m_BatchLodSelections.Clear();
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
            foreach (NativeList<int> counters in m_BatchCounters)
            {
                counters.Dispose();
            }
            m_BatchCounters.Clear();
#endif
            m_BatchBufferCount = 0;
        }
    }
}
