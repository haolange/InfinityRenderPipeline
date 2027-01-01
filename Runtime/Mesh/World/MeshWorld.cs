using System;
using System.Collections.Generic;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Jobs;
using InfinityTech.Core.Geometry;
using InfinityTech.Rendering.GPUResource;

namespace InfinityTech.Rendering.MeshPipeline
{
    /// <summary>Counters for the debugger, tests and the runtime probe. Frame counters reset in <see cref="MeshWorld.BeginFrame"/>.</summary>
    public sealed class MeshWorldStats
    {
        public int passCacheCount;
        public int commandCount;
        public int passCacheBuilds;
        // GPU view occlusion refinement producers, draw-list producers and the kernels they dispatch.
        public int viewProductions;
        public int drawListProductions;
        public int drawListKernelDispatches;
        // CPU multi-view culling jobs scheduled this frame: one per view batch with any live list.
        public int viewCullingJobs;
        public long uploadedBytes;
        internal Camera camera;
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
        public int viewUploadPasses;
        public long lodEvaluations;
        public long planeTests;
        public long lightPlaneTests;
        internal readonly List<MeshListDrawStat> listDrawStats = new List<MeshListDrawStat>(64);
#endif

        internal void BeginFrame()
        {
            camera = null;
            viewProductions = 0;
            drawListProductions = 0;
            drawListKernelDispatches = 0;
            viewCullingJobs = 0;
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
            viewUploadPasses = 0;
            lodEvaluations = 0;
            planeTests = 0;
            lightPlaneTests = 0;
            listDrawStats.Clear();
#endif
        }

        internal void BeginCamera(Camera camera) => this.camera = camera;

#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
        internal void RecordDrawList(string passToken, string backend, int viewIndex, int drawCount, int instanceCount,
            long indirectArgsBytes, long instanceToEntityBytes, long instanceFadeBytes)
        {
            listDrawStats.Add(new MeshListDrawStat
            {
                passToken = passToken,
                backend = backend,
                viewIndex = viewIndex,
                drawCount = drawCount,
                instanceCount = instanceCount,
                indirectArgsBytes = indirectArgsBytes,
                instanceToEntityBytes = instanceToEntityBytes,
                instanceFadeBytes = instanceFadeBytes
            });
        }
#endif
    }

    /// <summary>
    /// The mesh world: entity, element, section and material tables, their GPU residency, one pass cache per entry of the
    /// pass table its owner hands it, and the draw backends. One world per render context. Structural edits go through
    /// <see cref="MeshWorldUpdate"/>; poses (transform and bounds) are written outside transactions and do not take part in
    /// undo.
    /// </summary>
    public sealed partial class MeshWorld : IDisposable
    {
        private const int k_InitialCapacity = 1024;
        private static int s_NextWorldId;

        private SlotTable<MeshEntity> m_Entities;
        private NativeList<float4x4> m_EntityTransforms;
        private NativeList<BoundingBox> m_EntityBounds;
        private NativeList<int> m_EntityToDynamic;
        private SlotTable<MeshElementSet> m_ElementSets;
        private NativeList<MeshElementSetElement> m_SetElements;
        private ElementSpanAllocator m_SpanAllocator;
        private NativeParallelMultiHashMap<ulong, int> m_ElementSetBuckets;
        private NativeList<MeshElementSetElement> m_ScratchSetElements;
        private int m_LiveSetElementCount;
        private SlotTable<MeshSection> m_Sections;
        private SlotTable<MeshMaterial> m_Materials;
        private NativeParallelHashMap<SectionKey, int> m_SectionLookup;
        private NativeParallelHashMap<ulong, int> m_MaterialLookup;
        private DirtyPageBitmap m_TransformDirty;
        private DirtyPageBitmap m_EntityDirty;

        private TransformAccessArray m_DynamicTransforms;
        private NativeList<int> m_DynamicToEntity;
        private NativeList<MeshEntityBounds> m_DynamicBounds;
        private MeshEntityGrid m_Grid;

        private bool m_Disposed;

        /// <summary>Process-unique identity, used to keep transform versions and visibility results of different worlds apart.</summary>
        public int worldId
        {
            get;
        }
        /// <summary>Compute_MeshDrawPipeline: transform versions on every backend, view and draw-list producers on GPU indirect.</summary>
        internal ComputeShader meshDrawShader
        {
            get;
        }
        /// <summary>Advances with the live entities, their sets, flags, layers, material states and mobility; never with a pose.</summary>
        public int structuralRevision
        {
            get;
            private set;
        }
        /// <summary>
        /// Advances only together with a transform-dirty slot: <see cref="MeshTransformVersionCache.Prepare"/> throws on a new
        /// revision without one. A change of mobility alone moves nothing and does not advance it.
        /// </summary>
        public ulong transformRevision
        {
            get;
            private set;
        }
        /// <summary>
        /// Static cell-grid generation: the static entities' membership, poses, layers and visible, shadow and indirect flags.
        /// Motion of a dynamic entity does not change it.
        /// </summary>
        internal int staticGridRevision
        {
            get;
            private set;
        }
        /// <summary>Dynamic cell-grid generation.</summary>
        internal int dynamicGridRevision
        {
            get;
            private set;
        }
        internal ulong setRangesRevision
        {
            get;
            private set;
        }
        public readonly MeshWorldStats stats = new MeshWorldStats();

        public int entityCount => m_Entities.LiveCount;
        public int elementSetCount => m_ElementSets.LiveCount;
        public int setElementCount => m_LiveSetElementCount;
        public int sectionCount => m_Sections.LiveCount;
        public int materialCount => m_Materials.LiveCount;
        public int entityHighWater => m_Entities.HighWater;
        public int elementSetHighWater => m_ElementSets.HighWater;
        public int setElementHighWater => m_SpanAllocator.HighWater;
        public int dynamicEntityCount => m_DynamicToEntity.Length;

        internal NativeArray<MeshEntity> entities => m_Entities.Items;
        internal NativeArray<uint> entityGenerations => m_Entities.Generations;
        internal NativeArray<float4x4> entityTransforms => m_EntityTransforms.AsArray();
        internal NativeArray<BoundingBox> entityBounds => m_EntityBounds.AsArray();
        internal NativeArray<int> entityToDynamic => m_EntityToDynamic.AsArray();
        internal NativeArray<int> dynamicToEntity => m_DynamicToEntity.AsArray();
        internal MeshEntityGrid grid => m_Grid;

        /// <summary>Schedules a cell-grid rebuild when either grid revision is newer than the published build. Does not wait.</summary>
        internal void ScheduleGridBuild() => m_Grid.ScheduleBuild(this);

        private void TouchOccupiedGrid(int entityIndex)
        {
            if (m_EntityToDynamic[entityIndex] >= 0)
            {
                dynamicGridRevision++;
            }
            else
            {
                staticGridRevision++;
            }
        }

        private void TouchBothGrids()
        {
            staticGridRevision++;
            dynamicGridRevision++;
        }
        internal NativeArray<MeshElementSet> elementSets => m_ElementSets.Items;
        internal NativeArray<uint> elementSetGenerations => m_ElementSets.Generations;
        internal NativeArray<MeshElementSetElement> setElements => m_SetElements.AsArray();
        internal NativeArray<MeshSection> sections => m_Sections.Items;
        internal NativeArray<MeshMaterial> materials => m_Materials.Items;

        /// <param name="passes">The pipeline's pass table (R1: data of the pipeline, not of the mesh mechanism). LightModes are
        /// unique and queue ranges lie inside the render queues; a <see cref="MeshPassId"/> indexes it.</param>
        internal MeshWorld(ResourcePool resourcePool, ComputeShader meshDrawShader, MeshPassDesc[] passes)
        {
            m_Passes = ValidatePasses(passes);
            if (resourcePool == null)
            {
                throw new ArgumentNullException(nameof(resourcePool));
            }
            if (meshDrawShader == null)
            {
                throw new ArgumentNullException(nameof(meshDrawShader));
            }
            worldId = System.Threading.Interlocked.Increment(ref s_NextWorldId);
            this.meshDrawShader = meshDrawShader;
            m_Entities = new SlotTable<MeshEntity>(k_InitialCapacity);
            m_EntityTransforms = new NativeList<float4x4>(k_InitialCapacity, Allocator.Persistent);
            m_EntityBounds = new NativeList<BoundingBox>(k_InitialCapacity, Allocator.Persistent);
            m_EntityToDynamic = new NativeList<int>(k_InitialCapacity, Allocator.Persistent);
            m_ElementSets = new SlotTable<MeshElementSet>(256);
            m_SetElements = new NativeList<MeshElementSetElement>(1024, Allocator.Persistent);
            m_SpanAllocator.Init(64);
            m_ElementSetBuckets = new NativeParallelMultiHashMap<ulong, int>(256, Allocator.Persistent);
            m_ScratchSetElements = new NativeList<MeshElementSetElement>(64, Allocator.Persistent);
            m_Sections = new SlotTable<MeshSection>(k_InitialCapacity);
            m_Materials = new SlotTable<MeshMaterial>(k_InitialCapacity);
            m_SectionLookup = new NativeParallelHashMap<SectionKey, int>(k_InitialCapacity, Allocator.Persistent);
            m_MaterialLookup = new NativeParallelHashMap<ulong, int>(k_InitialCapacity, Allocator.Persistent);
            m_TransformDirty.Init();
            m_EntityDirty.Init();
            m_DynamicTransforms = new TransformAccessArray(256);
            m_DynamicToEntity = new NativeList<int>(256, Allocator.Persistent);
            m_DynamicBounds = new NativeList<MeshEntityBounds>(256, Allocator.Persistent);
            m_Grid = new MeshEntityGrid();
            InitializeTransaction();
            m_Gpu = new MeshWorldGPU(this, resourcePool);
            m_ResourcePool = resourcePool;
            m_CPUBackend = new MeshDrawCPUBackend(resourcePool);
            m_GPUBackend = new MeshDrawGPUBackend(resourcePool, meshDrawShader);
            CreatePassCaches();
        }

        public bool IsAlive(MeshEntityId id) => id.IsValid && m_Entities.IsLive((int)id.Index, id.Generation);
        public bool IsAlive(MeshElementSetId id) => id.IsValid && m_ElementSets.IsLive((int)id.Index, id.Generation);
        internal bool IsEntitySlotLive(int index) => m_Entities.IsLive(index);
        internal bool IsElementSetSlotLive(int index) => m_ElementSets.IsLive(index);

        public bool TryGetEntity(MeshEntityId id, out MeshEntity entity)
        {
            bool alive = IsAlive(id);
            entity = alive ? m_Entities[(int)id.Index] : default;
            return alive;
        }

        public bool TryGetElementSet(MeshElementSetId id, out MeshElementSet elementSet)
        {
            bool alive = IsAlive(id);
            elementSet = alive ? m_ElementSets[(int)id.Index] : default;
            return alive;
        }

        public MeshElementSetId GetEntityElementSet(MeshEntityId id)
        {
            if (!IsAlive(id))
            {
                return MeshElementSetId.Invalid;
            }
            int setIndex = m_Entities[(int)id.Index].elementSetIndex;
            if (setIndex < 0 || !m_ElementSets.IsLive(setIndex))
            {
                return MeshElementSetId.Invalid;
            }
            return new MeshElementSetId((uint)setIndex, m_ElementSets.GenerationOf(setIndex));
        }

        public bool TryGetPose(MeshEntityId id, out float4x4 localToWorld, out BoundingBox bounds)
        {
            bool alive = IsAlive(id);
            localToWorld = alive ? m_EntityTransforms[(int)id.Index] : float4x4.identity;
            bounds = alive ? m_EntityBounds[(int)id.Index] : default;
            return alive;
        }

        public bool TryGetSection(MeshSectionId id, out MeshSection section)
        {
            bool alive = id.IsValid && m_Sections.IsLive((int)id.Index, id.Generation);
            section = alive ? m_Sections[(int)id.Index] : default;
            return alive;
        }

        public bool TryGetMaterial(MeshMaterialId id, out MeshMaterial material)
        {
            bool alive = id.IsValid && m_Materials.IsLive((int)id.Index, id.Generation);
            material = alive ? m_Materials[(int)id.Index] : default;
            return alive;
        }

        /// <summary>
        /// Writes one entity pose outside transactions. Used for explicit static pose notifications.
        /// </summary>
        public void WriteEntityPose(MeshEntityId id, in float4x4 localToWorld, in BoundingBox bounds)
        {
            ThrowIfDisposed();
            if (m_TransactionOpen)
            {
                throw new InvalidOperationException("Entity poses are written outside MeshWorldUpdate transactions.");
            }
            if (!IsAlive(id))
            {
                throw new ArgumentException("WriteEntityPose requires a live entity.", nameof(id));
            }
            int index = (int)id.Index;
            if (m_EntityTransforms[index].Equals(localToWorld) && m_EntityBounds[index].Equals(bounds))
            {
                return;
            }
            m_Grid.Complete();
            m_EntityTransforms[index] = localToWorld;
            m_EntityBounds[index] = bounds;
            m_TransformDirty.Mark(index);
            m_EntityDirty.Mark(index);
            if (m_EntityToDynamic[index] < 0)
            {
                staticGridRevision++;
            }
            else
            {
                dynamicGridRevision++;
            }
            transformRevision++;
        }

        #region Dynamic poses
        [BurstCompile]
        private struct MeshDynamicPoseJob : IJobParallelForTransform
        {
            [ReadOnly] public NativeArray<int> dynamicToEntity;
            [ReadOnly] public NativeArray<MeshEntityBounds> bounds;
            [NativeDisableParallelForRestriction] public NativeArray<float4x4> entityTransforms;
            [NativeDisableParallelForRestriction] public NativeArray<BoundingBox> entityBounds;
            [WriteOnly] public NativeArray<byte> changed;

            public void Execute(int index, TransformAccess transform)
            {
                int entity = dynamicToEntity[index];
                float4x4 matrix = transform.localToWorldMatrix;
                bool same = matrix.Equals(entityTransforms[entity]);
                changed[index] = (byte)(same ? 0 : 1);
                if (same)
                {
                    return;
                }
                entityTransforms[entity] = matrix;
                entityBounds[entity] = bounds[index].ToWorld(matrix);
            }
        }

        [BurstCompile]
        private struct MeshDynamicDirtyJob : IJob
        {
            [ReadOnly] public NativeArray<byte> changed;
            [ReadOnly] public NativeArray<int> dynamicToEntity;
            public NativeArray<ulong> transformWords;
            public NativeArray<ulong> entityWords;
            public NativeArray<int> changedCount;

            public void Execute()
            {
                int count = 0;
                for (int i = 0; i < changed.Length; ++i)
                {
                    if (changed[i] == 0)
                    {
                        continue;
                    }
                    int entity = dynamicToEntity[i];
                    DirtyPageBitmap.Mark(transformWords, entity);
                    DirtyPageBitmap.Mark(entityWords, entity);
                    count++;
                }
                changedCount[0] = count;
            }
        }

        /// <summary>
        /// Reads every dynamic entity's Transform in parallel and writes changed poses by entity index; a second job marks
        /// the dirty pages. Revisions advance once when any pose changed.
        /// </summary>
        public void UpdateDynamicPoses()
        {
            ThrowIfDisposed();
            if (m_TransactionOpen)
            {
                throw new InvalidOperationException("Dynamic poses are read outside MeshWorldUpdate transactions.");
            }
            int count = m_DynamicToEntity.Length;
            if (count == 0)
            {
                return;
            }
            m_Grid.Complete();
            // Both live until the jobs complete inside this call (AGENTS R17: TempJob across scheduled jobs).
            var changed = new NativeArray<byte>(count, Allocator.TempJob, NativeArrayOptions.UninitializedMemory);
            var changedCount = new NativeArray<int>(1, Allocator.TempJob);
            JobHandle handle = new MeshDynamicPoseJob
            {
                dynamicToEntity = m_DynamicToEntity.AsArray(),
                bounds = m_DynamicBounds.AsArray(),
                entityTransforms = m_EntityTransforms.AsArray(),
                entityBounds = m_EntityBounds.AsArray(),
                changed = changed
            }.ScheduleReadOnly(m_DynamicTransforms, 64);
            handle = new MeshDynamicDirtyJob
            {
                changed = changed,
                dynamicToEntity = m_DynamicToEntity.AsArray(),
                transformWords = m_TransformDirty.Words(m_Entities.HighWater),
                entityWords = m_EntityDirty.Words(m_Entities.HighWater),
                changedCount = changedCount
            }.Schedule(handle);
            // Last reader of the pose jobs: the caller reads changedCount before record.
            handle.Complete();
            if (changedCount[0] > 0)
            {
                transformRevision++;
                dynamicGridRevision++;
            }
            changed.Dispose();
            changedCount.Dispose();
        }

        private void RegisterDynamic(int entity, Transform transform, in MeshEntityBounds bounds)
        {
            int slot = m_EntityToDynamic[entity];
            if (slot >= 0)
            {
                m_DynamicTransforms[slot] = transform;
                if (!m_DynamicBounds[slot].Equals(bounds))
                {
                    m_DynamicBounds[slot] = bounds;
                    WriteDerivedBounds(entity, bounds);
                    dynamicGridRevision++;
                }
                return;
            }
            m_EntityToDynamic[entity] = m_DynamicToEntity.Length;
            m_DynamicTransforms.Add(transform);
            m_DynamicToEntity.Add(entity);
            m_DynamicBounds.Add(bounds);
            WriteDerivedBounds(entity, bounds);
            structuralRevision++;
            TouchBothGrids();
        }

        // The world box of a dynamic entity follows its bounds at its last read transform until the pose job reads a new
        // one, so a changed margin applies without a transform change.
        private void WriteDerivedBounds(int entity, in MeshEntityBounds bounds)
        {
            BoundingBox world = bounds.ToWorld(m_EntityTransforms[entity]);
            if (m_EntityBounds[entity].Equals(world))
            {
                return;
            }
            m_EntityBounds[entity] = world;
            m_TransformDirty.Mark(entity);
            m_EntityDirty.Mark(entity);
            transformRevision++;
        }

        private void UnregisterDynamic(int entity)
        {
            int slot = m_EntityToDynamic[entity];
            if (slot < 0)
            {
                return;
            }
            int last = m_DynamicToEntity.Length - 1;
            int moved = m_DynamicToEntity[last];
            m_DynamicTransforms.RemoveAtSwapBack(slot);
            m_DynamicToEntity.RemoveAtSwapBack(slot);
            m_DynamicBounds.RemoveAtSwapBack(slot);
            if (moved != entity)
            {
                m_EntityToDynamic[moved] = slot;
            }
            m_EntityToDynamic[entity] = -1;
            structuralRevision++;
            TouchBothGrids();
        }

        public bool IsDynamic(MeshEntityId id) => IsAlive(id) && m_EntityToDynamic[(int)id.Index] >= 0;
        #endregion

        internal void CollectTransformDirtyRuns(NativeList<int2> runs) => m_TransformDirty.CollectRuns(runs, m_Entities.HighWater);
        internal void CollectEntityDirtyRuns(NativeList<int2> runs) => m_EntityDirty.CollectRuns(runs, m_Entities.HighWater);
        internal bool hasEntityDirty => m_EntityDirty.Any;
        internal void ClearTransformDirty() => m_TransformDirty.Clear();
        internal void ClearEntityDirty() => m_EntityDirty.Clear();

        private void ThrowIfDisposed()
        {
            if (m_Disposed)
            {
                throw new ObjectDisposedException(nameof(MeshWorld));
            }
        }

        public void Dispose()
        {
            if (m_Disposed)
            {
                return;
            }
            if (m_TransactionOpen)
            {
                throw new InvalidOperationException("MeshWorld cannot be disposed while a MeshWorldUpdate is open.");
            }
            m_Disposed = true;
            var failures = new List<Exception>();
            void Release(Action action)
            {
                try
                {
                    action();
                }
                catch (Exception error)
                {
                    failures.Add(error);
                }
            }
            Release(DisposeFrameState);
            Release(() => m_Gpu.Dispose());
            foreach (MeshPassCache cache in m_PassCaches)
            {
                Release(cache.Dispose);
            }
            m_PassCaches.Clear();
            Release(m_CPUBackend.Dispose);
            Release(m_GPUBackend.Dispose);
            Release(DisposeTransaction);
            Release(m_Grid.Dispose);
            m_Entities.Dispose();
            m_EntityTransforms.Dispose();
            m_EntityBounds.Dispose();
            m_EntityToDynamic.Dispose();
            m_ElementSets.Dispose();
            m_SetElements.Dispose();
            m_SpanAllocator.Dispose();
            m_ElementSetBuckets.Dispose();
            m_ScratchSetElements.Dispose();
            m_Sections.Dispose();
            m_Materials.Dispose();
            m_SectionLookup.Dispose();
            m_MaterialLookup.Dispose();
            m_TransformDirty.Dispose();
            m_EntityDirty.Dispose();
            if (m_DynamicTransforms.isCreated)
            {
                m_DynamicTransforms.Dispose();
            }
            m_DynamicToEntity.Dispose();
            m_DynamicBounds.Dispose();
            if (failures.Count == 1)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failures[0]).Throw();
            }
            if (failures.Count > 1)
            {
                throw new AggregateException(failures);
            }
        }
    }
}
