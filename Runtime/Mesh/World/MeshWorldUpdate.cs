using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;
using InfinityTech.Core.Geometry;

namespace InfinityTech.Rendering.MeshPipeline
{
    /// <summary>One entity's membership facts at the start and end of a transaction. The old record is the first undo entry.</summary>
    internal struct MeshEntityChange
    {
        public int index;
        public byte hasOld;
        public byte hasNew;
        public MeshEntity oldRecord;
        public MeshEntity newRecord;
    }

    internal struct SlotUndo<T> where T : unmanaged
    {
        public int index;
        public uint generation;
        public bool wasLive;
        public T value;
    }

    public sealed partial class MeshWorld
    {
        private struct PendingMobility
        {
            public int entity;
            public uint generation;
            public Transform transform;
            public MeshEntityBounds bounds;
        }

        private bool m_TransactionOpen;
        private ulong m_TransactionGeneration;
        private NativeList<SlotUndo<MeshEntity>> m_EntityUndo;
        private NativeList<SlotUndo<MeshElementSet>> m_ElementSetUndo;
        private NativeList<SlotUndo<MeshSection>> m_SectionUndo;
        private NativeList<SlotUndo<MeshMaterial>> m_MaterialUndo;
        private NativeList<int> m_DirtyPassEntities;
        private NativeList<byte> m_EntityPassDirtyMark;
        private NativeList<int> m_DirtyPassSets;
        private NativeList<byte> m_SetPassDirtyMark;
        private NativeList<int> m_KilledEntities;
        private NativeList<int> m_PendingZeroRefSets;
        private NativeList<int> m_ReleasedSections;
        private NativeList<int> m_ReleasedMaterials;
        private NativeList<ulong> m_SnapshotTransformWords;
        private NativeList<ulong> m_SnapshotEntityWords;
        private readonly List<PendingMobility> m_PendingMobility = new List<PendingMobility>(16);
        private int m_SnapshotStructural;
        private ulong m_SnapshotTransform;
        private int m_SnapshotStaticGrid;
        private int m_SnapshotDynamicGrid;
        private int m_SnapshotLiveSetElementCount;

        internal bool isUpdating => m_TransactionOpen;

        private void InitializeTransaction()
        {
            m_EntityUndo = new NativeList<SlotUndo<MeshEntity>>(64, Allocator.Persistent);
            m_ElementSetUndo = new NativeList<SlotUndo<MeshElementSet>>(32, Allocator.Persistent);
            m_SectionUndo = new NativeList<SlotUndo<MeshSection>>(64, Allocator.Persistent);
            m_MaterialUndo = new NativeList<SlotUndo<MeshMaterial>>(64, Allocator.Persistent);
            m_DirtyPassEntities = new NativeList<int>(64, Allocator.Persistent);
            m_EntityPassDirtyMark = new NativeList<byte>(1024, Allocator.Persistent);
            m_DirtyPassSets = new NativeList<int>(32, Allocator.Persistent);
            m_SetPassDirtyMark = new NativeList<byte>(256, Allocator.Persistent);
            m_KilledEntities = new NativeList<int>(16, Allocator.Persistent);
            m_PendingZeroRefSets = new NativeList<int>(16, Allocator.Persistent);
            m_ReleasedSections = new NativeList<int>(16, Allocator.Persistent);
            m_ReleasedMaterials = new NativeList<int>(16, Allocator.Persistent);
            m_SnapshotTransformWords = new NativeList<ulong>(4, Allocator.Persistent);
            m_SnapshotEntityWords = new NativeList<ulong>(4, Allocator.Persistent);
        }

        private void DisposeTransaction()
        {
            m_EntityUndo.Dispose();
            m_ElementSetUndo.Dispose();
            m_SectionUndo.Dispose();
            m_MaterialUndo.Dispose();
            m_DirtyPassEntities.Dispose();
            m_EntityPassDirtyMark.Dispose();
            m_DirtyPassSets.Dispose();
            m_SetPassDirtyMark.Dispose();
            m_KilledEntities.Dispose();
            m_PendingZeroRefSets.Dispose();
            m_ReleasedSections.Dispose();
            m_ReleasedMaterials.Dispose();
            m_SnapshotTransformWords.Dispose();
            m_SnapshotEntityWords.Dispose();
        }

        public MeshWorldUpdate BeginUpdate()
        {
            ThrowIfDisposed();
            if (m_TransactionOpen)
            {
                throw new InvalidOperationException("A MeshWorldUpdate transaction is already open.");
            }
            m_Grid.Complete();
            m_TransactionOpen = true;
            m_TransactionGeneration++;
            m_SnapshotStructural = structuralRevision;
            m_SnapshotTransform = transformRevision;
            m_SnapshotStaticGrid = staticGridRevision;
            m_SnapshotDynamicGrid = dynamicGridRevision;
            m_SnapshotLiveSetElementCount = m_LiveSetElementCount;
            m_TransformDirty.CopyTo(m_SnapshotTransformWords);
            m_EntityDirty.CopyTo(m_SnapshotEntityWords);
            return new MeshWorldUpdate(this, m_TransactionGeneration);
        }

        internal bool IsUpdateActive(ulong generation) => m_TransactionOpen && generation == m_TransactionGeneration;

        private void RequireTransaction(ulong generation)
        {
            if (!IsUpdateActive(generation))
            {
                throw new InvalidOperationException("This MeshWorldUpdate lease is closed or belongs to an earlier transaction.");
            }
        }

        #region Undo log
        private void LogEntity(int index)
        {
            bool live = m_Entities.IsLive(index);
            m_EntityUndo.Add(new SlotUndo<MeshEntity> { index = index, generation = m_Entities.GenerationOf(index), wasLive = live, value = live ? m_Entities[index] : default });
        }

        private void LogElementSet(int index)
        {
            bool live = m_ElementSets.IsLive(index);
            m_ElementSetUndo.Add(new SlotUndo<MeshElementSet> { index = index, generation = m_ElementSets.GenerationOf(index), wasLive = live, value = live ? m_ElementSets[index] : default });
        }

        private void LogSection(int index)
        {
            bool live = m_Sections.IsLive(index);
            m_SectionUndo.Add(new SlotUndo<MeshSection> { index = index, generation = m_Sections.GenerationOf(index), wasLive = live, value = live ? m_Sections[index] : default });
        }

        private void LogMaterial(int index)
        {
            bool live = m_Materials.IsLive(index);
            m_MaterialUndo.Add(new SlotUndo<MeshMaterial> { index = index, generation = m_Materials.GenerationOf(index), wasLive = live, value = live ? m_Materials[index] : default });
        }

        private static void Replay<T>(ref SlotTable<T> table, NativeList<SlotUndo<T>> log) where T : unmanaged
        {
            for (int i = log.Length - 1; i >= 0; --i)
            {
                SlotUndo<T> entry = log[i];
                bool live = table.IsLive(entry.index);
                if (entry.wasLive)
                {
                    if (live)
                    {
                        table[entry.index] = entry.value;
                    }
                    else
                    {
                        table.Revive(entry.index, entry.generation, entry.value);
                    }
                }
                else
                {
                    // Allocated inside this transaction: kill it if still live and hand the slot back to the free list.
                    if (live)
                    {
                        table.Kill(entry.index);
                    }
                    table.Reclaim(entry.index);
                }
            }
            log.Clear();
        }
        #endregion

        private void MarkEntityDirtyForPass(int entity)
        {
            while (m_EntityPassDirtyMark.Length <= entity)
            {
                m_EntityPassDirtyMark.Add(0);
            }
            if (m_EntityPassDirtyMark[entity] != 0)
            {
                return;
            }
            m_EntityPassDirtyMark[entity] = 1;
            m_DirtyPassEntities.Add(entity);
        }

        private void MarkSetDirtyForPass(int setIndex)
        {
            while (m_SetPassDirtyMark.Length <= setIndex)
            {
                m_SetPassDirtyMark.Add(0);
            }
            if (m_SetPassDirtyMark[setIndex] != 0)
            {
                return;
            }
            m_SetPassDirtyMark[setIndex] = 1;
            m_DirtyPassSets.Add(setIndex);
        }

        private void MarkMaterialSetsDirty(int materialIndex)
        {
            for (int s = 0; s < m_ElementSets.HighWater; ++s)
            {
                if (!m_ElementSets.IsLive(s))
                {
                    continue;
                }
                MeshElementSet set = m_ElementSets[s];
                int end = set.elementOffset + set.elementCount;
                for (int e = set.elementOffset; e < end; ++e)
                {
                    if (m_SetElements[e].materialIndex == materialIndex)
                    {
                        MarkSetDirtyForPass(s);
                        break;
                    }
                }
            }
        }

        private void RequireEntity(MeshEntityId id)
        {
            if (!IsAlive(id))
            {
                throw new ArgumentException("The entity is not alive.", nameof(id));
            }
        }

        private static ulong MixHash(ulong hash, ulong value)
        {
            hash ^= value;
            hash *= 1099511628211ul;
            return hash;
        }

        private static ulong ComputeSetHash(in MeshLODChain lod, NativeList<MeshElementSetElement> elements, int offset, int count)
        {
            ulong hash = 14695981039346656037ul;
            hash = MixHash(hash, (ulong)lod.count);
            hash = MixHash(hash, math.asuint(lod.fadeWidth));
            for (int i = 0; i < 4; ++i)
            {
                hash = MixHash(hash, math.asuint(lod.screenSize0[i]));
                hash = MixHash(hash, math.asuint(lod.screenSize1[i]));
            }
            hash = MixHash(hash, (ulong)count);
            for (int i = 0; i < count; ++i)
            {
                MeshElementSetElement e = elements[offset + i];
                hash = MixHash(hash, (ulong)(uint)e.sectionIndex);
                hash = MixHash(hash, (ulong)(uint)e.materialIndex);
                hash = MixHash(hash, e.level);
            }
            return hash;
        }

        private bool MatchesElementSet(int setIndex, in MeshLODChain lod, NativeList<MeshElementSetElement> canonical)
        {
            if (!m_ElementSets.IsLive(setIndex))
            {
                return false;
            }
            MeshElementSet set = m_ElementSets[setIndex];
            if (!set.lod.Equals(lod) || set.elementCount != canonical.Length)
            {
                return false;
            }
            for (int i = 0; i < canonical.Length; ++i)
            {
                if (!m_SetElements[set.elementOffset + i].Equals(canonical[i]))
                {
                    return false;
                }
            }
            return true;
        }

        private void RemoveSetBucket(ulong hash, int setIndex)
        {
            if (!m_ElementSetBuckets.TryGetFirstValue(hash, out int candidate, out NativeParallelMultiHashMapIterator<ulong> iterator))
            {
                return;
            }
            do
            {
                if (candidate == setIndex)
                {
                    m_ElementSetBuckets.Remove(iterator);
                    return;
                }
            }
            while (m_ElementSetBuckets.TryGetNextValue(out candidate, ref iterator));
        }

        #region Structural edits
        internal MeshEntityId CreateEntity(ulong generation, in float4x4 localToWorld, in BoundingBox bounds, in MeshEntityDesc desc, int priority)
        {
            RequireTransaction(generation);
            RenderingLayerUtility.Validate(desc.renderingLayerMask);
            int index = m_Entities.Allocate(new MeshEntity { desc = desc, elementSetIndex = -1, priority = priority }, out uint entityGeneration);
            m_EntityUndo.Add(new SlotUndo<MeshEntity> { index = index, wasLive = false });
            while (m_EntityTransforms.Length <= index)
            {
                m_EntityTransforms.Add(float4x4.identity);
                m_EntityBounds.Add(default);
                m_EntityToDynamic.Add(-1);
            }
            m_EntityTransforms[index] = localToWorld;
            m_EntityBounds[index] = bounds;
            m_EntityToDynamic[index] = -1;
            m_TransformDirty.Mark(index);
            m_EntityDirty.Mark(index);
            MarkEntityDirtyForPass(index);
            structuralRevision++;
            transformRevision++;
            staticGridRevision++;
            return new MeshEntityId((uint)index, entityGeneration);
        }

        internal void SetEntityDesc(ulong generation, MeshEntityId id, in MeshEntityDesc desc)
        {
            RequireTransaction(generation);
            RequireEntity(id);
            RenderingLayerUtility.Validate(desc.renderingLayerMask);
            int index = (int)id.Index;
            MeshEntity entity = m_Entities[index];
            if (entity.desc.Equals(desc))
            {
                return;
            }
            LogEntity(index);
            bool membershipChanged = entity.desc.flags != desc.flags;
            // The facts readers of a grid revision follow: what the grid holds, and which entities cast shadows and affect
            // indirect lighting (global illumination's static casters).
            const EMeshEntityFlags gridFacts = EMeshEntityFlags.Visible | EMeshEntityFlags.CastShadow | EMeshEntityFlags.AffectIndirect;
            bool gridFactChanged = ((entity.desc.flags ^ desc.flags) & gridFacts) != 0
                || entity.desc.layerMask != desc.layerMask
                || entity.desc.sceneCullingMask != desc.sceneCullingMask
                || entity.desc.renderingLayerMask != desc.renderingLayerMask;
            entity.desc = desc;
            m_Entities[index] = entity;
            m_EntityDirty.Mark(index);
            if (membershipChanged)
            {
                MarkEntityDirtyForPass(index);
            }
            if (gridFactChanged)
            {
                TouchOccupiedGrid(index);
            }
            structuralRevision++;
        }

        internal void SetEntityMobility(ulong generation, MeshEntityId id, Transform transform, in MeshEntityBounds bounds)
        {
            RequireTransaction(generation);
            RequireEntity(id);
            m_PendingMobility.Add(new PendingMobility { entity = (int)id.Index, generation = id.Generation, transform = transform, bounds = bounds });
        }

        internal void SetEntityPriority(ulong generation, MeshEntityId id, int priority)
        {
            RequireTransaction(generation);
            RequireEntity(id);
            int index = (int)id.Index;
            MeshEntity entity = m_Entities[index];
            if (entity.priority == priority)
            {
                return;
            }
            LogEntity(index);
            entity.priority = priority;
            m_Entities[index] = entity;
        }

        internal void SetMaterialState(ulong generation, ulong materialId, in MeshMaterialState materialState)
        {
            RequireTransaction(generation);
            if (materialId == 0)
            {
                return;
            }
            if (m_MaterialLookup.TryGetValue(materialId, out int index))
            {
                SetMaterialState(index, materialState);
            }
        }

        internal MeshElementSetId SetEntityElementSet(ulong generation, MeshEntityId entityId, in MeshLODChain lod, ReadOnlySpan<MeshElementDesc> elements)
        {
            RequireTransaction(generation);
            RequireEntity(entityId);
            lod.ThrowIfInvalid();
            int entityIndex = (int)entityId.Index;
            if (elements.IsEmpty)
            {
                MeshEntity emptyEntity = m_Entities[entityIndex];
                if (emptyEntity.elementSetIndex >= 0)
                {
                    LogEntity(entityIndex);
                    ReleaseElementSet(emptyEntity.elementSetIndex);
                    emptyEntity.elementSetIndex = -1;
                    m_Entities[entityIndex] = emptyEntity;
                    m_EntityDirty.Mark(entityIndex);
                    MarkEntityDirtyForPass(entityIndex);
                    structuralRevision++;
                    TouchOccupiedGrid(entityIndex);
                }
                return MeshElementSetId.Invalid;
            }

            m_ScratchSetElements.Clear();
            for (int i = 0; i < elements.Length; ++i)
            {
                ref readonly MeshElementDesc elem = ref elements[i];
                if (elem.meshId == 0)
                {
                    throw new ArgumentException("An element requires a mesh.", nameof(elements));
                }
                if (elem.submesh < 0)
                {
                    throw new ArgumentOutOfRangeException(nameof(elements));
                }
                if (elem.level >= lod.count)
                {
                    throw new ArgumentOutOfRangeException(nameof(elements), elem.level, "The element's LOD level is outside its entity's chain.");
                }
            }
            bool allKnown = true;
            for (int i = 0; i < elements.Length; ++i)
            {
                ref readonly MeshElementDesc elem = ref elements[i];
                bool hasSection = m_SectionLookup.TryGetValue(new SectionKey(elem.meshId, elem.submesh), out int sectionIndex);
                if (!hasSection)
                {
                    allKnown = false;
                    sectionIndex = -1;
                }
                int materialIndex = -1;
                if (elem.materialId != 0)
                {
                    if (m_MaterialLookup.TryGetValue(elem.materialId, out materialIndex))
                    {
                        SetMaterialState(materialIndex, elem.materialState);
                    }
                    else
                    {
                        allKnown = false;
                        materialIndex = -1;
                    }
                }
                m_ScratchSetElements.Add(new MeshElementSetElement
                {
                    sectionIndex = sectionIndex,
                    materialIndex = materialIndex,
                    level = elem.level
                });
            }

            int setIndex = -1;
            if (allKnown)
            {
                m_ScratchSetElements.AsArray().Sort();
                ulong hash = ComputeSetHash(lod, m_ScratchSetElements, 0, m_ScratchSetElements.Length);
                if (m_ElementSetBuckets.TryGetFirstValue(hash, out int candidate, out NativeParallelMultiHashMapIterator<ulong> iterator))
                {
                    do
                    {
                        if (MatchesElementSet(candidate, lod, m_ScratchSetElements))
                        {
                            setIndex = candidate;
                            break;
                        }
                    }
                    while (m_ElementSetBuckets.TryGetNextValue(out candidate, ref iterator));
                }
            }

            if (setIndex < 0)
            {
                for (int i = 0; i < elements.Length; ++i)
                {
                    ref readonly MeshElementDesc elem = ref elements[i];
                    MeshSectionId section = AcquireSection(elem.meshId, elem.submesh);
                    MeshMaterialId material = AcquireMaterial(elem.materialId, elem.materialState);
                    m_ScratchSetElements[i] = new MeshElementSetElement
                    {
                        sectionIndex = (int)section.Index,
                        materialIndex = material.IsValid ? (int)material.Index : -1,
                        level = elem.level
                    };
                }
                m_ScratchSetElements.AsArray().Sort();
                int count = m_ScratchSetElements.Length;
                int offset = m_SpanAllocator.Allocate(count);
                while (m_SetElements.Length < m_SpanAllocator.HighWater)
                {
                    m_SetElements.Add(default);
                }
                var newSet = new MeshElementSet
                {
                    lod = lod,
                    elementOffset = offset,
                    elementCount = count,
                    refCount = 0
                };
                int cursor = 0;
                for (int level = 0; level < MeshLODChain.MaxLevels; ++level)
                {
                    int start = cursor;
                    while (cursor < count && m_ScratchSetElements[cursor].level == level)
                    {
                        m_SetElements[offset + cursor] = m_ScratchSetElements[cursor];
                        cursor++;
                    }
                    newSet.SetLevelRange(level, offset + start, cursor - start);
                }
                setIndex = m_ElementSets.Allocate(newSet, out _);
                m_ElementSetUndo.Add(new SlotUndo<MeshElementSet> { index = setIndex, wasLive = false });
                m_LiveSetElementCount += count;
                ulong hash = ComputeSetHash(lod, m_ScratchSetElements, 0, count);
                if (m_ElementSetBuckets.Count() >= m_ElementSetBuckets.Capacity)
                {
                    m_ElementSetBuckets.Capacity = math.max(256, m_ElementSetBuckets.Capacity * 2);
                }
                m_ElementSetBuckets.Add(hash, setIndex);
                MarkSetDirtyForPass(setIndex);
            }

            MeshEntity entity = m_Entities[entityIndex];
            int previousSet = entity.elementSetIndex;
            if (previousSet != setIndex)
            {
                LogEntity(entityIndex);
                if (previousSet >= 0)
                {
                    ReleaseElementSet(previousSet);
                }
                LogElementSet(setIndex);
                MeshElementSet set = m_ElementSets[setIndex];
                set.refCount++;
                m_ElementSets[setIndex] = set;
                entity.elementSetIndex = setIndex;
                m_Entities[entityIndex] = entity;
                m_EntityDirty.Mark(entityIndex);
                MarkEntityDirtyForPass(entityIndex);
                structuralRevision++;
                if ((previousSet < 0) != (setIndex < 0))
                {
                    TouchOccupiedGrid(entityIndex);
                }
            }
            return new MeshElementSetId((uint)setIndex, m_ElementSets.GenerationOf(setIndex));
        }

        private void ReleaseElementSet(int setIndex)
        {
            LogElementSet(setIndex);
            MeshElementSet set = m_ElementSets[setIndex];
            set.refCount--;
            m_ElementSets[setIndex] = set;
            if (set.refCount == 0)
            {
                m_PendingZeroRefSets.Add(setIndex);
                MarkSetDirtyForPass(setIndex);
            }
        }

        internal void RemoveEntity(ulong generation, MeshEntityId id)
        {
            RequireTransaction(generation);
            RequireEntity(id);
            int index = (int)id.Index;
            int setIndex = m_Entities[index].elementSetIndex;
            if (setIndex >= 0)
            {
                ReleaseElementSet(setIndex);
            }
            LogEntity(index);
            m_Entities.Kill(index);
            m_KilledEntities.Add(index);
            m_PendingMobility.Add(new PendingMobility { entity = index, generation = id.Generation, transform = null });
            m_TransformDirty.Mark(index);
            m_EntityDirty.Mark(index);
            MarkEntityDirtyForPass(index);
            TouchOccupiedGrid(index);
            structuralRevision++;
            transformRevision++;
        }

        private void SetMaterialState(int index, in MeshMaterialState state)
        {
            MeshMaterial material = m_Materials[index];
            if (material.state.Equals(state))
            {
                return;
            }
            LogMaterial(index);
            material.state = state;
            m_Materials[index] = material;
            MarkMaterialSetsDirty(index);
            structuralRevision++;
        }

        private MeshSectionId AcquireSection(ulong meshId, int submesh)
        {
            var key = new SectionKey(meshId, submesh);
            if (m_SectionLookup.TryGetValue(key, out int index))
            {
                LogSection(index);
                MeshSection section = m_Sections[index];
                section.refCount++;
                m_Sections[index] = section;
                return new MeshSectionId((uint)index, m_Sections.GenerationOf(index));
            }
            index = m_Sections.Allocate(new MeshSection { meshId = meshId, submesh = submesh, refCount = 1 }, out uint generation);
            m_SectionUndo.Add(new SlotUndo<MeshSection> { index = index, wasLive = false });
            if (m_SectionLookup.Count() >= m_SectionLookup.Capacity)
            {
                m_SectionLookup.Capacity = math.max(256, m_SectionLookup.Capacity * 2);
            }
            m_SectionLookup.Add(key, index);
            return new MeshSectionId((uint)index, generation);
        }

        private void ReleaseSection(int index)
        {
            LogSection(index);
            MeshSection section = m_Sections[index];
            section.refCount--;
            m_Sections[index] = section;
            if (section.refCount == 0)
            {
                m_ReleasedSections.Add(index);
            }
        }

        private MeshMaterialId AcquireMaterial(ulong materialId, in MeshMaterialState state)
        {
            if (materialId == 0)
            {
                return MeshMaterialId.Invalid;
            }
            if (m_MaterialLookup.TryGetValue(materialId, out int index))
            {
                SetMaterialState(index, state);
                LogMaterial(index);
                MeshMaterial material = m_Materials[index];
                material.refCount++;
                m_Materials[index] = material;
                return new MeshMaterialId((uint)index, m_Materials.GenerationOf(index));
            }
            index = m_Materials.Allocate(new MeshMaterial { materialId = materialId, state = state, refCount = 1 }, out uint generation);
            m_MaterialUndo.Add(new SlotUndo<MeshMaterial> { index = index, wasLive = false });
            if (m_MaterialLookup.Count() >= m_MaterialLookup.Capacity)
            {
                m_MaterialLookup.Capacity = math.max(256, m_MaterialLookup.Capacity * 2);
            }
            m_MaterialLookup.Add(materialId, index);
            return new MeshMaterialId((uint)index, generation);
        }

        private void ReleaseMaterial(int index)
        {
            if (index < 0)
            {
                return;
            }
            LogMaterial(index);
            MeshMaterial material = m_Materials[index];
            material.refCount--;
            m_Materials[index] = material;
            if (material.refCount == 0)
            {
                m_ReleasedMaterials.Add(index);
            }
        }
        #endregion

        #region Commit and rollback
        internal void Commit(ulong generation)
        {
            RequireTransaction(generation);
            var changes = new NativeList<MeshEntityChange>(math.max(1, m_DirtyPassEntities.Length), Allocator.Temp);
            try
            {
                BuildPassChanges(changes);
                NativeArray<MeshEntityChange> changeArray = changes.AsArray();
                NativeArray<int> dirtySets = m_DirtyPassSets.AsArray();
                foreach (MeshPassCache cache in m_PassCaches)
                {
                    cache.Prepare(this, changeArray, dirtySets);
                }

                // Published: nothing below may roll back, so reclaimed slots can never be revived.
                m_TransactionOpen = false;
                try
                {
                    PublishCommit(changeArray);
                }
                finally
                {
                    ClearTransactionState();
                    PublishStats();
                }
            }
            finally
            {
                changes.Dispose();
            }
        }

        private void BuildPassChanges(NativeList<MeshEntityChange> changes)
        {
            int undoCount = m_EntityUndo.Length;
            var firstUndo = new NativeParallelHashMap<int, int>(math.max(1, undoCount), Allocator.Temp);
            try
            {
                for (int u = 0; u < undoCount; ++u)
                {
                    firstUndo.TryAdd(m_EntityUndo[u].index, u);
                }
                for (int i = 0; i < m_DirtyPassEntities.Length; ++i)
                {
                    int index = m_DirtyPassEntities[i];
                    if (!firstUndo.TryGetValue(index, out int undoIndex))
                    {
                        throw new InvalidOperationException($"Mesh entity {index} is dirty for a pass without an undo record.");
                    }
                    SlotUndo<MeshEntity> first = m_EntityUndo[undoIndex];
                    bool live = IsEntitySlotLive(index);
                    changes.Add(new MeshEntityChange
                    {
                        index = index,
                        hasOld = (byte)(first.wasLive ? 1 : 0),
                        hasNew = (byte)(live ? 1 : 0),
                        oldRecord = first.wasLive ? first.value : default,
                        newRecord = live ? m_Entities[index] : default
                    });
                }
            }
            finally
            {
                firstUndo.Dispose();
            }
        }

        private void PublishCommit(NativeArray<MeshEntityChange> changes)
        {
            foreach (int entity in m_KilledEntities)
            {
                m_Entities.Reclaim(entity);
            }
            foreach (PendingMobility pending in m_PendingMobility)
            {
                bool alive = m_Entities.IsLive(pending.entity, pending.generation);
                if (alive && pending.transform != null)
                {
                    RegisterDynamic(pending.entity, pending.transform, pending.bounds);
                }
                else
                {
                    UnregisterDynamic(pending.entity);
                }
            }
            bool setsMutated = m_DirtyPassSets.Length > 0;
            foreach (MeshPassCache cache in m_PassCaches)
            {
                cache.Apply(this, changes);
            }
            foreach (int setIndex in m_PendingZeroRefSets)
            {
                if (!m_ElementSets.IsLive(setIndex) || m_ElementSets[setIndex].refCount != 0)
                {
                    continue;
                }
                MeshElementSet set = m_ElementSets[setIndex];
                int end = set.elementOffset + set.elementCount;
                for (int e = set.elementOffset; e < end; ++e)
                {
                    MeshElementSetElement elem = m_SetElements[e];
                    ReleaseSection(elem.sectionIndex);
                    ReleaseMaterial(elem.materialIndex);
                }
                ulong hash = ComputeSetHash(set.lod, m_SetElements, set.elementOffset, set.elementCount);
                RemoveSetBucket(hash, setIndex);
                m_SpanAllocator.Free(set.elementOffset, set.elementCount);
                m_LiveSetElementCount -= set.elementCount;
                m_ElementSets.Kill(setIndex);
                m_ElementSets.Reclaim(setIndex);
                setsMutated = true;
            }
            if (setsMutated)
            {
                setRangesRevision++;
            }
            foreach (int index in m_ReleasedSections)
            {
                if (!m_Sections.IsLive(index) || m_Sections[index].refCount != 0)
                {
                    continue;
                }
                MeshSection section = m_Sections[index];
                m_SectionLookup.Remove(new SectionKey(section.meshId, section.submesh));
                m_Sections.Kill(index);
                m_Sections.Reclaim(index);
            }
            foreach (int index in m_ReleasedMaterials)
            {
                if (!m_Materials.IsLive(index) || m_Materials[index].refCount != 0)
                {
                    continue;
                }
                m_MaterialLookup.Remove(m_Materials[index].materialId);
                m_Materials.Kill(index);
                m_Materials.Reclaim(index);
            }
        }

        internal void Rollback(ulong generation)
        {
            if (!IsUpdateActive(generation))
            {
                return;
            }
            foreach (MeshPassCache cache in m_PassCaches)
            {
                cache.DiscardPrepared();
            }
            ReplayElementSets();
            Replay(ref m_Entities, m_EntityUndo);
            ReplayKeyed(ref m_Sections, m_SectionUndo, m_SectionLookup);
            ReplayKeyed(ref m_Materials, m_MaterialUndo, m_MaterialLookup);
            structuralRevision = m_SnapshotStructural;
            transformRevision = m_SnapshotTransform;
            staticGridRevision = m_SnapshotStaticGrid;
            dynamicGridRevision = m_SnapshotDynamicGrid;
            m_LiveSetElementCount = m_SnapshotLiveSetElementCount;
            m_TransformDirty.Restore(m_SnapshotTransformWords);
            m_EntityDirty.Restore(m_SnapshotEntityWords);
            ClearTransactionState();
            m_TransactionOpen = false;
        }

        private void ReplayElementSets()
        {
            for (int i = m_ElementSetUndo.Length - 1; i >= 0; --i)
            {
                SlotUndo<MeshElementSet> entry = m_ElementSetUndo[i];
                bool live = m_ElementSets.IsLive(entry.index);
                if (entry.wasLive)
                {
                    if (live)
                    {
                        m_ElementSets[entry.index] = entry.value;
                    }
                    else
                    {
                        m_ElementSets.Revive(entry.index, entry.generation, entry.value);
                    }
                }
                else
                {
                    if (live)
                    {
                        MeshElementSet created = m_ElementSets[entry.index];
                        ulong hash = ComputeSetHash(created.lod, m_SetElements, created.elementOffset, created.elementCount);
                        RemoveSetBucket(hash, entry.index);
                        m_SpanAllocator.Free(created.elementOffset, created.elementCount);
                        m_ElementSets.Kill(entry.index);
                    }
                    m_ElementSets.Reclaim(entry.index);
                }
            }
            m_ElementSetUndo.Clear();
        }

        private static void ReplayKeyed(ref SlotTable<MeshSection> table, NativeList<SlotUndo<MeshSection>> log, NativeParallelHashMap<SectionKey, int> lookup)
        {
            foreach (SlotUndo<MeshSection> entry in log)
            {
                if (table.IsLive(entry.index))
                {
                    lookup.Remove(new SectionKey(table[entry.index].meshId, table[entry.index].submesh));
                }
                if (entry.wasLive)
                {
                    lookup.Remove(new SectionKey(entry.value.meshId, entry.value.submesh));
                }
            }
            var touched = new NativeList<int>(log.Length, Allocator.Temp);
            foreach (SlotUndo<MeshSection> entry in log)
            {
                touched.Add(entry.index);
            }
            Replay(ref table, log);
            foreach (int index in touched)
                if (table.IsLive(index))
                {
                    lookup[new SectionKey(table[index].meshId, table[index].submesh)] = index;
                }
            touched.Dispose();
        }

        private static void ReplayKeyed(ref SlotTable<MeshMaterial> table, NativeList<SlotUndo<MeshMaterial>> log, NativeParallelHashMap<ulong, int> lookup)
        {
            foreach (SlotUndo<MeshMaterial> entry in log)
            {
                if (table.IsLive(entry.index))
                {
                    lookup.Remove(table[entry.index].materialId);
                }
                if (entry.wasLive)
                {
                    lookup.Remove(entry.value.materialId);
                }
            }
            var touched = new NativeList<int>(log.Length, Allocator.Temp);
            foreach (SlotUndo<MeshMaterial> entry in log)
            {
                touched.Add(entry.index);
            }
            Replay(ref table, log);
            foreach (int index in touched)
                if (table.IsLive(index))
                {
                    lookup[table[index].materialId] = index;
                }
            touched.Dispose();
        }

        private void ClearTransactionState()
        {
            m_EntityUndo.Clear();
            m_ElementSetUndo.Clear();
            m_SectionUndo.Clear();
            m_MaterialUndo.Clear();
            foreach (int entity in m_DirtyPassEntities)
            {
                m_EntityPassDirtyMark[entity] = 0;
            }
            m_DirtyPassEntities.Clear();
            foreach (int setIndex in m_DirtyPassSets)
            {
                m_SetPassDirtyMark[setIndex] = 0;
            }
            m_DirtyPassSets.Clear();
            m_KilledEntities.Clear();
            m_PendingZeroRefSets.Clear();
            m_ReleasedSections.Clear();
            m_ReleasedMaterials.Clear();
            m_PendingMobility.Clear();
        }

        private void PublishStats()
        {
            int commands = 0;
            foreach (MeshPassCache cache in m_PassCaches)
            {
                commands += cache.commandCount;
            }
            stats.passCacheCount = m_PassCaches.Count;
            stats.commandCount = commands;
        }
        #endregion
    }

    /// <summary>
    /// One structural transaction on a <see cref="MeshWorld"/>. Dispose without <see cref="Commit"/> rolls every edit back.
    /// The lease carries the transaction generation; a copied or expired lease cannot edit a newer transaction.
    /// </summary>
    public readonly struct MeshWorldUpdate : IDisposable
    {
        private readonly MeshWorld m_World;
        private readonly ulong m_Generation;

        internal MeshWorldUpdate(MeshWorld world, ulong generation)
        {
            m_World = world;
            m_Generation = generation;
        }

        private MeshWorld world => m_World ?? throw new InvalidOperationException("Default MeshWorldUpdate.");

        public MeshEntityId CreateEntity(in float4x4 localToWorld, in BoundingBox bounds, in MeshEntityDesc desc, int priority = 0)
            => world.CreateEntity(m_Generation, localToWorld, bounds, desc, priority);

        public void SetEntityDesc(MeshEntityId entity, in MeshEntityDesc desc) => world.SetEntityDesc(m_Generation, entity, desc);

        /// <summary>A non-null transform makes the entity dynamic: its pose is read from the transform every frame.</summary>
        public void SetEntityMobility(MeshEntityId entity, Transform dynamicTransform, in MeshEntityBounds bounds)
            => world.SetEntityMobility(m_Generation, entity, dynamicTransform, bounds);

        public MeshElementSetId SetEntityElementSet(MeshEntityId entity, in MeshLODChain lod, ReadOnlySpan<MeshElementDesc> elements)
            => world.SetEntityElementSet(m_Generation, entity, lod, elements);

        public void SetEntityPriority(MeshEntityId entity, int priority) => world.SetEntityPriority(m_Generation, entity, priority);

        public void SetMaterialState(ulong materialId, in MeshMaterialState materialState)
            => world.SetMaterialState(m_Generation, materialId, materialState);

        public void RemoveEntity(MeshEntityId entity) => world.RemoveEntity(m_Generation, entity);

        public void Commit() => world.Commit(m_Generation);

        public void Rollback() => m_World?.Rollback(m_Generation);

        public void Dispose() => Rollback();
    }
}
