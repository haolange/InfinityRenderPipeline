using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.UnifiedRayTracing;
using UnityEngine.SceneManagement;
using InfinityTech.Core;
using InfinityTech.Rendering.GPUResource;
using InfinityTech.Rendering.MeshPipeline;
using InfinityTech.Rendering.RenderGraph;
using InfinityTech.Rendering.SceneModules;
#if UNITY_EDITOR
using UnityEditor;
#endif

namespace InfinityTech.Rendering.Pipeline
{
    public enum ERayTracingBackend
    {
        Unavailable = 0,
        Hardware = 1,
        Compute = 2
    }

    public sealed class InfinityRayTracingEnvironment : IDisposable, IRGPassQueueObserver
    {
        const string VisibilityShaderPath = InfinityRenderPipelineGlobalSettings.PackagePath + "/" + InfinityRenderPipelineRayTracingShaders.VisibilityRTAOPath;
        const string NoInstancesReason = "URT accel has no mesh instances.";

        internal readonly struct GeometryInstance : IEquatable<GeometryInstance>
        {
            internal readonly ulong owner;
            internal readonly bool native;
            internal readonly Mesh mesh;
            internal readonly int section;
            internal readonly Matrix4x4 matrix;
            // The instance's slot in the instance table (its instance ID) and its caster set membership.
            internal readonly int slot;
            internal readonly uint mask;

            internal GeometryInstance(ulong owner, bool native, Mesh mesh, int section, Matrix4x4 matrix, int slot, uint mask)
            {
                this.owner = owner;
                this.native = native;
                this.mesh = mesh;
                this.section = section;
                this.matrix = matrix;
                this.slot = slot;
                this.mask = mask;
            }

            public bool Equals(GeometryInstance other) => owner == other.owner && native == other.native
                && mesh == other.mesh && section == other.section && matrix.Equals(other.matrix);
        }

        readonly struct CustomInstanceKey : IEquatable<CustomInstanceKey>
        {
            public readonly ulong entityHandle;
            public readonly int elementIndex;

            public CustomInstanceKey(ulong entityHandle, int elementIndex)
            {
                this.entityHandle = entityHandle;
                this.elementIndex = elementIndex;
            }

            public bool Equals(CustomInstanceKey other) => entityHandle == other.entityHandle && elementIndex == other.elementIndex;
            public override bool Equals(object obj) => obj is CustomInstanceKey other && Equals(other);
            public override int GetHashCode() => HashCode.Combine(entityHandle, elementIndex);
        }

        // A Unified Ray Tracing instance handle is opaque: the compute backend obfuscates it, so any int value, negative
        // included, can be valid. A custom instance always holds one; a native instance holds one only while active.
        struct TrackedCustomInstance
        {
            public int accelHandle;
            // The instance's slot in the instance table, which is also its instance ID.
            public int slot;
            public uint mask;
            public RayTracingInstanceRecord record;
            public int entityIndex;
            public ulong meshId;
            public Mesh mesh;
            public int section;
            public Matrix4x4 matrix;
        }

        readonly struct CustomMatrixUpdate
        {
            public readonly CustomInstanceKey key;
            public readonly Matrix4x4 matrix;

            public CustomMatrixUpdate(CustomInstanceKey key, in Matrix4x4 matrix)
            {
                this.key = key;
                this.matrix = matrix;
            }
        }

        readonly ResourcePool m_ResourcePool;
        RayTracingContext m_Context;
        RayTracingResources m_Resources;
        IRayTracingAccelStruct m_Accel;
        IRayTracingShader m_Shader;
        // The global illumination Ray visibility producer; null when its shader is missing (that backend is then not ready).
        IRayTracingShader m_GlobalIlluminationVisibilityShader;
        BufferHandle m_GlobalIlluminationTraceScratchHandle;
        GraphicsBuffer m_FallbackGlobalIlluminationTraceScratch;

        BufferHandle m_BuildScratchBufferHandle;
        BufferHandle m_TraceScratchBufferHandle;
        readonly List<BufferHandle> m_RetiredScratchBufferHandles = new List<BufferHandle>(4);
        GraphicsBuffer m_FallbackBuildScratch;
        GraphicsBuffer m_FallbackTraceScratch;

        readonly Dictionary<ulong, Mesh> m_MeshCache = new Dictionary<ulong, Mesh>(128);
        readonly Dictionary<CustomInstanceKey, TrackedCustomInstance> m_CustomInstances = new Dictionary<CustomInstanceKey, TrackedCustomInstance>(128);
        readonly HashSet<CustomInstanceKey> m_SeenCustomKeys = new HashSet<CustomInstanceKey>();
        readonly List<CustomInstanceKey> m_RemoveCustomScratch = new List<CustomInstanceKey>(64);
        readonly List<CustomMatrixUpdate> m_UpdateCustomScratch = new List<CustomMatrixUpdate>(64);

        // Per slot of the scene's NativeRendererTable: the table versions this environment last applied and the instances (one
        // per submesh) it holds for that renderer.
        struct TrackedNativeSection
        {
            public int subMesh;
            public int accelHandle;
            // The instance's slot in the instance table, which is also its instance ID.
            public int slot;
        }

        sealed class TrackedNativeRenderer
        {
            public uint generation;
            public int contentVersion, recordVersion, poseVersion;
            public bool present;
            public ulong owner;
            public Mesh mesh;
            public Matrix4x4 matrix;
            public uint mask;
            public RayTracingInstanceRecord record;
            public readonly List<TrackedNativeSection> sections = new List<TrackedNativeSection>(2);
        }

        readonly List<TrackedNativeRenderer> m_NativeRenderers = new List<TrackedNativeRenderer>(256);

        // The instance table (RayTracingInstanceRecord by instance ID). A removed instance's slot is reused only after the
        // reuse fence of the frame that removed it, since in-flight frames may still trace the old structure.
        NativeList<RayTracingInstanceRecord> m_InstanceRecords = new NativeList<RayTracingInstanceRecord>(256, Allocator.Persistent);
        readonly List<int> m_FreeInstanceSlots = new List<int>(64);
        readonly List<int> m_RetiredInstanceSlots = new List<int>(64);
        BufferHandle m_InstanceRecordBufferHandle;
        readonly List<BufferHandle> m_RetiredInstanceRecordBufferHandles = new List<BufferHandle>(2);
        bool m_InstanceRecordsDirty;
        bool m_InstanceUploadQueued;
        readonly InstanceUploadObserver m_InstanceUploadObserver;

        readonly List<GeometryInstance> m_CollectedGeometry = new List<GeometryInstance>(128);

        int m_SyncedStructural = -1;
        ulong m_SyncedTransform = ulong.MaxValue;
        int m_NextFakeHandle = 1;
#if UNITY_EDITOR
        static int s_MeshImportEpoch;
        int m_SyncedMeshImportEpoch;
#endif
        int m_InstanceCount;
        bool m_NeedsBuild;
        bool m_BuildQueued;
        bool m_Disposed;

        internal IReadOnlyList<GeometryInstance> Geometry => m_CollectedGeometry;
        // The instance table changed since its last upload.
        internal bool InstanceRecordsDirty => m_InstanceRecordsDirty;
        internal NativeArray<RayTracingInstanceRecord> InstanceRecords => m_InstanceRecords.AsArray();
        internal bool NeedsBuild => m_NeedsBuild && !m_BuildQueued;
        public ERayTracingBackend BackendKind { get; private set; } = ERayTracingBackend.Unavailable;
        public string BlockReason { get; private set; } = "URT context is not created.";

        internal int IncrementalAddCount { get; private set; }
        internal int IncrementalUpdateCount { get; private set; }
        internal int IncrementalRemoveCount { get; private set; }
        internal int ClearCount { get; private set; }

        public IRayTracingAccelStruct Accel => m_Accel;
        public IRayTracingShader Shader => m_Shader;

        public IRayTracingShader GlobalIlluminationVisibilityShader => m_GlobalIlluminationVisibilityShader;
        public int InstanceCount => m_InstanceCount;
        public bool IsReady => !m_Disposed && m_Context != null && m_Accel != null && m_Shader != null;

        internal RayTracingBackend Backend => IsReady ? m_Context.BackendType
            : throw new InvalidOperationException("URT context is not ready.");

        public InfinityRayTracingEnvironment() : this(null)
        {
        }

        internal InfinityRayTracingEnvironment(ResourcePool resourcePool)
        {
            m_ResourcePool = resourcePool;
            m_InstanceUploadObserver = new InstanceUploadObserver(this);
#if UNITY_EDITOR
            m_SyncedMeshImportEpoch = s_MeshImportEpoch;
#endif
        }

        internal static CustomSamplerId OcclusionSampler(RayTracingBackend backend) => backend switch
        {
            RayTracingBackend.Compute => CustomSamplerId.ComputeRayTracedOcclusion,
            RayTracingBackend.Hardware => CustomSamplerId.RayTracingOcclusion,
            _ => throw new ArgumentOutOfRangeException(nameof(backend))
        };

        internal void SetBlockReason(string reason)
        {
            BlockReason = reason ?? string.Empty;
        }

        public void TryInitialize()
        {
            RayTracingBackend backend = RayTracingContext.IsBackendSupported(RayTracingBackend.Hardware) ? RayTracingBackend.Hardware : RayTracingBackend.Compute;
            TryInitialize(backend);
        }

        // Initializes on one named backend; tests name the compute backend on a device that prefers hardware.
        internal void TryInitialize(RayTracingBackend backend)
        {
            if (m_Disposed || IsReady || !LoadResources())
            {
                return;
            }

            if (!RayTracingContext.IsBackendSupported(backend))
            {
                BackendKind = ERayTracingBackend.Unavailable;
                BlockReason = "No UnifiedRayTracing backend is supported on this GPU.";
                return;
            }
            CreateContext(backend);
        }

        bool LoadResources()
        {
            m_Resources = new RayTracingResources();
            bool loaded = m_Resources.LoadFromRenderPipelineResources();
#if UNITY_EDITOR
            if (!loaded)
            {
                m_Resources.Load();
                loaded = m_Resources.geometryPoolKernels != null && m_Resources.buildHlbvh != null;
            }
#endif
            if (!loaded)
            {
                BlockReason = "UnifiedRayTracing resources are missing (RayTracingRenderPipelineResources / CoreRP kernels).";
                BackendKind = ERayTracingBackend.Unavailable;
            }
            return loaded;
        }

        void CreateContext(RayTracingBackend backend)
        {
            BackendKind = backend == RayTracingBackend.Hardware ? ERayTracingBackend.Hardware : ERayTracingBackend.Compute;
            try
            {
                m_Context = new RayTracingContext(backend, m_Resources);
                m_Accel = m_Context.CreateAccelerationStructure(new AccelerationStructureOptions
                {
                    buildFlags = BuildFlags.PreferFastBuild
                });

                UnityEngine.Object shaderAsset = null;
                if (GraphicsSettings.TryGetRenderPipelineSettings(out InfinityRenderPipelineRayTracingShaders rtShaders) && rtShaders != null)
                {
                    shaderAsset = backend == RayTracingBackend.Hardware
                        ? (UnityEngine.Object)rtShaders.visibilityRTAORayTracingShader
                        : rtShaders.visibilityRTAOComputeShader;
                }
                if (shaderAsset != null)
                {
                    m_Shader = m_Context.CreateRayTracingShader(shaderAsset);
                }
#if UNITY_EDITOR
                else
                {
                    m_Shader = m_Context.LoadRayTracingShader(VisibilityShaderPath);
                }
#endif
                // The global illumination Ray producer; without its asset that backend is not ready and nothing else changes.
                UnityEngine.Object visibilityAsset = rtShaders == null ? null : backend == RayTracingBackend.Hardware
                    ? (UnityEngine.Object)rtShaders.globalIlluminationVisibilityRayTracingShader
                    : rtShaders.globalIlluminationVisibilityComputeShader;
                if (visibilityAsset != null)
                {
                    m_GlobalIlluminationVisibilityShader = m_Context.CreateRayTracingShader(visibilityAsset);
                }
                if (m_Shader == null)
                {
                    BlockReason = "VisibilityRTAO.urtshader failed to load.";
                    BackendKind = ERayTracingBackend.Unavailable;
                    DisposeContextOnly();
                    return;
                }
            }
            catch (Exception error)
            {
                BlockReason = "URT context create failed: " + error.Message;
                BackendKind = ERayTracingBackend.Unavailable;
                DisposeContextOnly();
                return;
            }

            BlockReason = string.Empty;
        }

        /// <param name="natives">The scene's native renderers, synced this frame by its owner.</param>
        internal void CollectGeometry(MeshWorld world, NativeRendererTable natives)
        {
            SyncInternal(world, natives);
            m_CollectedGeometry.Clear();
            foreach (KeyValuePair<CustomInstanceKey, TrackedCustomInstance> pair in m_CustomInstances)
            {
                TrackedCustomInstance inst = pair.Value;
                m_CollectedGeometry.Add(new GeometryInstance(pair.Key.entityHandle, false, inst.mesh, inst.section, inst.matrix, inst.slot, inst.mask));
            }
            foreach (TrackedNativeRenderer native in m_NativeRenderers)
            {
                if (!native.present)
                {
                    continue;
                }
                foreach (TrackedNativeSection section in native.sections)
                {
                    m_CollectedGeometry.Add(new GeometryInstance(native.owner, true, native.mesh, section.subMesh, native.matrix, section.slot, native.mask));
                }
            }
        }

        public void SyncGeometry(MeshWorld world, NativeRendererTable natives)
        {
            if (!IsReady)
            {
                return;
            }
            SyncInternal(world, natives);
        }

        void SyncInternal(MeshWorld world, NativeRendererTable natives)
        {
            IncrementalAddCount = 0;
            IncrementalUpdateCount = 0;
            IncrementalRemoveCount = 0;

            bool anyMutation = false;
#if UNITY_EDITOR
            if (m_SyncedMeshImportEpoch != s_MeshImportEpoch)
            {
                anyMutation = ReleaseInstancesAfterMeshImport();
                m_SyncedMeshImportEpoch = s_MeshImportEpoch;
            }
#endif
            anyMutation |= SyncCustomInstances(world);
            anyMutation |= SyncNativeInstances(natives);

            int activeNative = 0;
            foreach (TrackedNativeRenderer native in m_NativeRenderers)
            {
                activeNative += native.present ? native.sections.Count : 0;
            }
            m_InstanceCount = m_CustomInstances.Count + activeNative;

            if (anyMutation)
            {
                m_BuildQueued = false;
                m_NeedsBuild = m_InstanceCount > 0;
            }

            if (m_InstanceCount == 0)
            {
                BlockReason = NoInstancesReason;
            }
            else if (string.Equals(BlockReason, NoInstancesReason, StringComparison.Ordinal))
            {
                BlockReason = string.Empty;
            }
        }

#if UNITY_EDITOR
        // A mesh import updates the Mesh object in place: its reference and EntityId stay, so neither tracking nor the
        // backend's BLAS cache (keyed by EntityId) sees new geometry. Every instance leaves the acceleration structure,
        // which frees every BLAS, before this sync registers the scene again from the imported data.
        internal static void NotifyMeshesImported()
        {
            unchecked
            {
                ++s_MeshImportEpoch;
            }
        }

        bool ReleaseInstancesAfterMeshImport()
        {
            if (m_CustomInstances.Count == 0 && m_NativeRenderers.Count == 0)
            {
                return false;
            }
            m_Accel?.ClearInstances();
            ClearCount++;
            foreach (TrackedCustomInstance instance in m_CustomInstances.Values)
            {
                m_RetiredInstanceSlots.Add(instance.slot);
            }
            foreach (TrackedNativeRenderer native in m_NativeRenderers)
            {
                foreach (TrackedNativeSection section in native.sections)
                {
                    m_RetiredInstanceSlots.Add(section.slot);
                }
            }
            m_CustomInstances.Clear();
            // Every native renderer is registered again from the imported data at the next sync.
            m_NativeRenderers.Clear();
            m_SyncedStructural = -1;
            m_SyncedTransform = ulong.MaxValue;
            return true;
        }
#endif

        bool SyncCustomInstances(MeshWorld world)
        {
            if (world == null)
            {
                return false;
            }

            bool mutated = false;
            int structural = world.structuralRevision;
            ulong transformRev = world.transformRevision;
            if (structural == m_SyncedStructural && transformRev == m_SyncedTransform)
            {
                return false;
            }

            NativeArray<float4x4> transforms = world.entityTransforms;
            if (structural != m_SyncedStructural)
            {
                m_SeenCustomKeys.Clear();
                NativeArray<MeshEntity> entities = world.entities;
                NativeArray<uint> entityGenerations = world.entityGenerations;
                NativeArray<MeshElementSet> elementSets = world.elementSets;
                NativeArray<MeshElementSetElement> setElements = world.setElements;
                NativeArray<MeshSection> sections = world.sections;

                for (int entity = 0; entity < world.entityHighWater; ++entity)
                {
                    if (!world.IsEntitySlotLive(entity))
                    {
                        continue;
                    }
                    MeshEntity entityRecord = entities[entity];
                    if ((entityRecord.desc.flags & EMeshEntityFlags.Visible) == 0 || entityRecord.elementSetIndex < 0)
                    {
                        continue;
                    }
                    MeshElementSet set = elementSets[entityRecord.elementSetIndex];
                    set.GetLevelRange(0, out int levelOffset, out int levelCount);
                    ulong entityHandle = ((ulong)entityGenerations[entity] << 32) | (uint)entity;
                    Matrix4x4 matrix = transforms[entity];
                    uint mask = RayTracingInstanceRecord.InstanceMask(entityRecord.desc.flags, world.entityToDynamic[entity] >= 0);
                    RayTracingInstanceRecord record = RayTracingInstanceRecord.Create(math.tzcnt(entityRecord.desc.layerMask), entityRecord.desc.renderingLayerMask);

                    for (int elemIndex = 0; elemIndex < levelCount; ++elemIndex)
                    {
                        MeshElementSetElement element = setElements[levelOffset + elemIndex];
                        MeshSection section = sections[element.sectionIndex];
                        Mesh mesh = ResolveCachedMesh(section.meshId);
                        if (mesh == null || !mesh.HasVertexAttribute(VertexAttribute.Position) || section.submesh >= mesh.subMeshCount)
                        {
                            continue;
                        }

                        var key = new CustomInstanceKey(entityHandle, elemIndex);
                        m_SeenCustomKeys.Add(key);

                        if (m_CustomInstances.TryGetValue(key, out TrackedCustomInstance existing))
                        {
                            if (existing.meshId == section.meshId && existing.section == section.submesh && ReferenceEquals(existing.mesh, mesh))
                            {
                                existing.entityIndex = entity;
                                if (existing.mask != mask || !existing.record.Equals(record))
                                {
                                    UpdateAccelRecord(existing.accelHandle, existing.slot, mask, in record);
                                    existing.mask = mask;
                                    existing.record = record;
                                    IncrementalUpdateCount++;
                                    mutated = true;
                                }
                                if (!existing.matrix.Equals(matrix))
                                {
                                    UpdateAccelTransform(existing.accelHandle, in matrix);
                                    existing.matrix = matrix;
                                    IncrementalUpdateCount++;
                                    mutated = true;
                                }
                                m_CustomInstances[key] = existing;
                            }
                            else
                            {
                                RemoveAccelInstance(existing.accelHandle, existing.slot);
                                IncrementalRemoveCount++;
                                int replacementHandle = AddAccelInstance(mesh, section.submesh, in matrix, mask, in record, out int replacementSlot);
                                IncrementalAddCount++;
                                mutated = true;
                                m_CustomInstances[key] = new TrackedCustomInstance
                                {
                                    accelHandle = replacementHandle,
                                    slot = replacementSlot,
                                    mask = mask,
                                    record = record,
                                    entityIndex = entity,
                                    meshId = section.meshId,
                                    mesh = mesh,
                                    section = section.submesh,
                                    matrix = matrix
                                };
                            }
                        }
                        else
                        {
                            int newHandle = AddAccelInstance(mesh, section.submesh, in matrix, mask, in record, out int newSlot);
                            IncrementalAddCount++;
                            mutated = true;
                            m_CustomInstances.Add(key, new TrackedCustomInstance
                            {
                                accelHandle = newHandle,
                                slot = newSlot,
                                mask = mask,
                                record = record,
                                entityIndex = entity,
                                meshId = section.meshId,
                                mesh = mesh,
                                section = section.submesh,
                                matrix = matrix
                            });
                        }
                    }
                }

                m_RemoveCustomScratch.Clear();
                foreach (CustomInstanceKey key in m_CustomInstances.Keys)
                {
                    if (!m_SeenCustomKeys.Contains(key))
                    {
                        m_RemoveCustomScratch.Add(key);
                    }
                }
                for (int i = 0; i < m_RemoveCustomScratch.Count; ++i)
                {
                    CustomInstanceKey deadKey = m_RemoveCustomScratch[i];
                    TrackedCustomInstance removed = m_CustomInstances[deadKey];
                    RemoveAccelInstance(removed.accelHandle, removed.slot);
                    m_CustomInstances.Remove(deadKey);
                    IncrementalRemoveCount++;
                    mutated = true;
                }

                m_SyncedStructural = structural;
                m_SyncedTransform = transformRev;
                return mutated;
            }

            m_UpdateCustomScratch.Clear();
            foreach (KeyValuePair<CustomInstanceKey, TrackedCustomInstance> pair in m_CustomInstances)
            {
                TrackedCustomInstance inst = pair.Value;
                Matrix4x4 nextMatrix = transforms[inst.entityIndex];
                if (!inst.matrix.Equals(nextMatrix))
                {
                    m_UpdateCustomScratch.Add(new CustomMatrixUpdate(pair.Key, in nextMatrix));
                }
            }
            for (int i = 0; i < m_UpdateCustomScratch.Count; ++i)
            {
                CustomMatrixUpdate update = m_UpdateCustomScratch[i];
                TrackedCustomInstance inst = m_CustomInstances[update.key];
                UpdateAccelTransform(inst.accelHandle, in update.matrix);
                inst.matrix = update.matrix;
                m_CustomInstances[update.key] = inst;
                IncrementalUpdateCount++;
                mutated = true;
            }
            m_SyncedTransform = transformRev;
            return mutated;
        }

        // Applies the table's changes since this environment last read it: a renderer that appeared, disappeared or changed
        // its mesh or active state has its instances removed and added again, a changed caster record updates the instances'
        // records and masks in place, a moved one updates their transforms.
        bool SyncNativeInstances(NativeRendererTable natives)
        {
            bool mutated = false;
            for (int slot = 0; slot < natives.slotCount; ++slot)
            {
                if (slot == m_NativeRenderers.Count)
                {
                    m_NativeRenderers.Add(new TrackedNativeRenderer());
                }
                NativeRenderer entry = natives[slot];
                TrackedNativeRenderer tracked = m_NativeRenderers[slot];
                bool want = entry.live && entry.active && entry.mesh != null;
                bool replaced = tracked.generation != entry.generation || tracked.contentVersion != entry.contentVersion;
                if (tracked.present && (!want || replaced))
                {
                    foreach (TrackedNativeSection section in tracked.sections)
                    {
                        RemoveAccelInstance(section.accelHandle, section.slot);
                        IncrementalRemoveCount++;
                    }
                    tracked.sections.Clear();
                    tracked.present = false;
                    mutated = true;
                }
                if (want && !tracked.present)
                {
                    NativeRecord(entry, out tracked.mask, out tracked.record);
                    tracked.owner = entry.id;
                    tracked.mesh = entry.mesh;
                    tracked.matrix = entry.localToWorld;
                    for (int subMesh = 0; subMesh < entry.mesh.subMeshCount; ++subMesh)
                    {
                        int handle = AddAccelInstance(entry.mesh, subMesh, in tracked.matrix, tracked.mask, in tracked.record, out int instanceSlot);
                        tracked.sections.Add(new TrackedNativeSection { subMesh = subMesh, accelHandle = handle, slot = instanceSlot });
                        IncrementalAddCount++;
                    }
                    tracked.present = true;
                    mutated = true;
                }
                else if (want)
                {
                    if (tracked.recordVersion != entry.recordVersion)
                    {
                        NativeRecord(entry, out uint mask, out RayTracingInstanceRecord record);
                        if (mask != tracked.mask || !record.Equals(tracked.record))
                        {
                            tracked.mask = mask;
                            tracked.record = record;
                            foreach (TrackedNativeSection section in tracked.sections)
                            {
                                UpdateAccelRecord(section.accelHandle, section.slot, mask, in record);
                            }
                            mutated = true;
                        }
                    }
                    if (tracked.poseVersion != entry.poseVersion && !tracked.matrix.Equals(entry.localToWorld))
                    {
                        tracked.matrix = entry.localToWorld;
                        foreach (TrackedNativeSection section in tracked.sections)
                        {
                            UpdateAccelTransform(section.accelHandle, in tracked.matrix);
                            IncrementalUpdateCount++;
                        }
                        mutated = true;
                    }
                }
                tracked.generation = entry.generation;
                tracked.contentVersion = entry.contentVersion;
                tracked.recordVersion = entry.recordVersion;
                tracked.poseVersion = entry.poseVersion;
            }
            return mutated;
        }

        // A native renderer that casts shadows occludes light visibility for global illumination, statically when it is a
        // static shadow caster, which is also the transport geometry the bake cooks; its record carries its layer and
        // rendering layers.
        static void NativeRecord(in NativeRenderer entry, out uint mask, out RayTracingInstanceRecord record)
        {
            bool shadows = entry.castsShadow;
            mask = RayTracingInstanceRecord.InstanceMask(entry.staticShadowCaster && shadows, shadows, !entry.staticShadowCaster);
            record = RayTracingInstanceRecord.Create(entry.layer, entry.renderingLayers);
        }

        Mesh ResolveCachedMesh(ulong meshUnityId)
        {
            if (meshUnityId == 0 || meshUnityId == ulong.MaxValue)
            {
                return null;
            }
            if (m_MeshCache.TryGetValue(meshUnityId, out Mesh cached) && cached != null)
            {
                return cached;
            }
            Mesh resolved = UnityEntityId.ToObject<Mesh>(meshUnityId);
            if (resolved != null)
            {
                m_MeshCache[meshUnityId] = resolved;
            }
            return resolved;
        }

        int AllocateInstanceSlot(in RayTracingInstanceRecord record)
        {
            int slot;
            if (m_FreeInstanceSlots.Count > 0)
            {
                slot = m_FreeInstanceSlots[m_FreeInstanceSlots.Count - 1];
                m_FreeInstanceSlots.RemoveAt(m_FreeInstanceSlots.Count - 1);
                m_InstanceRecords[slot] = record;
            }
            else
            {
                slot = m_InstanceRecords.Length;
                m_InstanceRecords.Add(record);
            }
            m_InstanceRecordsDirty = true;
            return slot;
        }

        int AddAccelInstance(Mesh mesh, int subMesh, in Matrix4x4 matrix, uint mask, in RayTracingInstanceRecord record, out int slot)
        {
            slot = AllocateInstanceSlot(record);
            if (m_Accel == null)
            {
                return m_NextFakeHandle++;
            }
            var desc = new MeshInstanceDesc(mesh, subMesh)
            {
                localToWorldMatrix = matrix,
                mask = mask,
                instanceID = (uint)slot,
                opaqueGeometry = true
            };
            return m_Accel.AddInstance(desc);
        }

        void UpdateAccelRecord(int handle, int slot, uint mask, in RayTracingInstanceRecord record)
        {
            m_InstanceRecords[slot] = record;
            m_InstanceRecordsDirty = true;
            if (m_Accel != null)
            {
                m_Accel.UpdateInstanceMask(handle, mask);
            }
        }

        void UpdateAccelTransform(int handle, in Matrix4x4 matrix)
        {
            if (m_Accel != null)
            {
                m_Accel.UpdateInstanceTransform(handle, matrix);
            }
        }

        void RemoveAccelInstance(int handle, int slot)
        {
            m_RetiredInstanceSlots.Add(slot);
            if (m_Accel != null)
            {
                m_Accel.RemoveInstance(handle);
            }
        }

        // The instance table's GPU buffer, grown to hold every slot; the frame-scope scene pass uploads the table into it
        // when it changed and binds it for the kernels that read hits.
        internal GraphicsBuffer PrepareInstanceRecordBuffer()
        {
            if (m_ResourcePool == null)
            {
                throw new InvalidOperationException("The ray tracing instance table needs the render context's resource pool.");
            }
            int required = Mathf.Max(1, m_InstanceRecords.Length);
            if (m_InstanceRecordBufferHandle.buffer == null || m_InstanceRecordBufferHandle.buffer.count < required)
            {
                if (m_InstanceRecordBufferHandle.buffer != null)
                {
                    m_RetiredInstanceRecordBufferHandles.Add(m_InstanceRecordBufferHandle);
                }
                int stride = System.Runtime.InteropServices.Marshal.SizeOf<RayTracingInstanceRecord>();
                var descriptor = new BufferDescriptor(Mathf.NextPowerOfTwo(Mathf.Max(256, required)), stride, GraphicsBuffer.Target.Structured) { name = "RayTracingInstances" };
                m_InstanceRecordBufferHandle = m_ResourcePool.GetBuffer(descriptor);
                m_InstanceRecordsDirty = true;
            }
            return m_InstanceRecordBufferHandle.buffer;
        }

        // The queue observer of the instance table upload: a queued upload cleans the table, a failed queue or a frame that
        // is not accepted leaves it dirty, so the next frame uploads again.
        internal IRGPassQueueObserver instanceUploadObserver => m_InstanceUploadObserver;

        sealed class InstanceUploadObserver : IRGPassQueueObserver
        {
            readonly InfinityRayTracingEnvironment m_Owner;

            internal InstanceUploadObserver(InfinityRayTracingEnvironment owner)
            {
                m_Owner = owner;
            }

            public void OnQueued()
            {
                m_Owner.m_InstanceRecordsDirty = false;
                m_Owner.m_InstanceUploadQueued = true;
            }

            public void OnQueueFailed() => m_Owner.m_InstanceRecordsDirty = true;
        }

        void IRGPassQueueObserver.OnQueued() => m_BuildQueued = true;

        void IRGPassQueueObserver.OnQueueFailed()
        {
            m_NeedsBuild = true;
            m_BuildQueued = false;
        }

        internal void CompleteFrame(bool accepted)
        {
            if (m_InstanceUploadQueued && !accepted)
            {
                m_InstanceRecordsDirty = true;
            }
            m_InstanceUploadQueued = false;
            if (m_BuildQueued)
            {
                m_NeedsBuild = !accepted;
            }
            m_BuildQueued = false;
        }

        public GraphicsBuffer PrepareBuildScratch()
        {
            ulong bytes = m_Accel.GetBuildScratchBufferRequiredSizeInBytes();
            return AcquireScratchBuffer(ref m_BuildScratchBufferHandle, ref m_FallbackBuildScratch, "URTBuildScratch", bytes);
        }

        public GraphicsBuffer PrepareTraceScratch(uint width, uint height)
        {
            ulong bytes = m_Shader.GetTraceScratchBufferRequiredSizeInBytes(width, height, 1);
            return AcquireScratchBuffer(ref m_TraceScratchBufferHandle, ref m_FallbackTraceScratch, "URTTraceScratch", bytes);
        }

        public GraphicsBuffer PrepareGlobalIlluminationTraceScratch(uint width, uint height)
        {
            ulong bytes = m_GlobalIlluminationVisibilityShader.GetTraceScratchBufferRequiredSizeInBytes(width, height, 1);
            return AcquireScratchBuffer(ref m_GlobalIlluminationTraceScratchHandle, ref m_FallbackGlobalIlluminationTraceScratch, "URTGlobalIlluminationTraceScratch", bytes);
        }

        GraphicsBuffer AcquireScratchBuffer(ref BufferHandle bufferHandle, ref GraphicsBuffer fallbackBuffer, string bufferName, ulong bytes)
        {
            int requiredCount = Mathf.Max(1, Mathf.CeilToInt(bytes / 4.0f));
            if (m_ResourcePool != null)
            {
                if (bufferHandle.buffer != null && bufferHandle.buffer.count >= requiredCount)
                {
                    return bufferHandle.buffer;
                }
                if (bufferHandle.buffer != null)
                {
                    m_RetiredScratchBufferHandles.Add(bufferHandle);
                }
                int capacity = Mathf.NextPowerOfTwo(Mathf.Max(256, requiredCount));
                var descriptor = new BufferDescriptor(capacity, 4, GraphicsBuffer.Target.Structured) { name = bufferName };
                bufferHandle = m_ResourcePool.GetBuffer(descriptor);
                return bufferHandle.buffer;
            }

            if (fallbackBuffer != null && fallbackBuffer.count >= requiredCount)
            {
                return fallbackBuffer;
            }
            fallbackBuffer?.Release();
            fallbackBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, Mathf.NextPowerOfTwo(Mathf.Max(256, requiredCount)), 4);
            return fallbackBuffer;
        }

        internal void FlushRetired(ResourceReuseFence reuseFence)
        {
            // Every frame that traced a removed instance's structure precedes this fence.
            m_FreeInstanceSlots.AddRange(m_RetiredInstanceSlots);
            m_RetiredInstanceSlots.Clear();
            if (m_ResourcePool == null)
            {
                return;
            }
            for (int i = 0; i < m_RetiredScratchBufferHandles.Count; ++i)
            {
                m_ResourcePool.ReleaseBuffer(m_RetiredScratchBufferHandles[i], reuseFence);
            }
            m_RetiredScratchBufferHandles.Clear();
            for (int i = 0; i < m_RetiredInstanceRecordBufferHandles.Count; ++i)
            {
                m_ResourcePool.ReleaseBuffer(m_RetiredInstanceRecordBufferHandles[i], reuseFence);
            }
            m_RetiredInstanceRecordBufferHandles.Clear();
        }

        public void Dispose()
        {
            if (m_Disposed)
            {
                return;
            }

            m_Disposed = true;
            m_CustomInstances.Clear();
            m_NativeRenderers.Clear();
            m_MeshCache.Clear();
            m_CollectedGeometry.Clear();
            DisposeContextOnly();
            if (m_InstanceRecords.IsCreated)
            {
                m_InstanceRecords.Dispose();
            }
            if (m_ResourcePool != null && m_InstanceRecordBufferHandle.buffer != null)
            {
                m_ResourcePool.ReleaseBuffer(m_InstanceRecordBufferHandle, default);
                m_InstanceRecordBufferHandle = default;
            }

            BackendKind = ERayTracingBackend.Unavailable;
            BlockReason = "URT environment was disposed.";
        }

        void DisposeContextOnly()
        {
            m_Shader = null;
            m_GlobalIlluminationVisibilityShader = null;
            m_Accel?.Dispose();
            m_Accel = null;
            m_Context?.Dispose();
            m_Context = null;

            if (m_ResourcePool != null)
            {
                if (m_BuildScratchBufferHandle.buffer != null)
                {
                    m_ResourcePool.ReleaseBuffer(m_BuildScratchBufferHandle, default);
                    m_BuildScratchBufferHandle = default;
                }
                if (m_TraceScratchBufferHandle.buffer != null)
                {
                    m_ResourcePool.ReleaseBuffer(m_TraceScratchBufferHandle, default);
                    m_TraceScratchBufferHandle = default;
                }
                if (m_GlobalIlluminationTraceScratchHandle.buffer != null)
                {
                    m_ResourcePool.ReleaseBuffer(m_GlobalIlluminationTraceScratchHandle, default);
                    m_GlobalIlluminationTraceScratchHandle = default;
                }
                FlushRetired(default);
            }
            m_FallbackBuildScratch?.Release();
            m_FallbackBuildScratch = null;
            m_FallbackTraceScratch?.Release();
            m_FallbackTraceScratch = null;
            m_FallbackGlobalIlluminationTraceScratch?.Release();
            m_FallbackGlobalIlluminationTraceScratch = null;
        }
    }
}
