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
            internal readonly bool caster;

            internal GeometryInstance(ulong owner, bool native, Mesh mesh, int section, Matrix4x4 matrix, int slot, bool caster)
            {
                this.owner = owner;
                this.native = native;
                this.mesh = mesh;
                this.section = section;
                this.matrix = matrix;
                this.slot = slot;
                this.caster = caster;
            }

            public bool Equals(GeometryInstance other) => owner == other.owner && native == other.native
                && mesh == other.mesh && section == other.section && matrix.Equals(other.matrix);
        }

        readonly struct NativeInstanceKey : IEquatable<NativeInstanceKey>
        {
            public readonly ulong rendererId;
            public readonly int subMesh;

            public NativeInstanceKey(ulong rendererId, int subMesh)
            {
                this.rendererId = rendererId;
                this.subMesh = subMesh;
            }

            public bool Equals(NativeInstanceKey other) => rendererId == other.rendererId && subMesh == other.subMesh;
            public override bool Equals(object obj) => obj is NativeInstanceKey other && Equals(other);
            public override int GetHashCode() => HashCode.Combine(rendererId, subMesh);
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
            public bool caster;
            public RayTracingInstanceRecord record;
            public int entityIndex;
            public ulong meshId;
            public Mesh mesh;
            public int section;
            public Matrix4x4 matrix;
        }

        struct TrackedNativeInstance
        {
            public int accelHandle;
            // Valid while active: the instance's slot in the instance table, which is also its instance ID.
            public int slot;
            public bool caster;
            public RayTracingInstanceRecord record;
            public bool active;
            public MeshRenderer renderer;
            public MeshFilter filter;
            public Mesh mesh;
            public int subMesh;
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

        readonly struct NativeMatrixUpdate
        {
            public readonly NativeInstanceKey key;
            public readonly Matrix4x4 matrix;

            public NativeMatrixUpdate(NativeInstanceKey key, in Matrix4x4 matrix)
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

        readonly Dictionary<NativeInstanceKey, TrackedNativeInstance> m_NativeInstances = new Dictionary<NativeInstanceKey, TrackedNativeInstance>(256);
        readonly HashSet<NativeInstanceKey> m_SeenNativeKeys = new HashSet<NativeInstanceKey>();
        readonly List<NativeInstanceKey> m_RemoveNativeScratch = new List<NativeInstanceKey>(64);
        readonly List<NativeInstanceKey> m_RefreshNativeScratch = new List<NativeInstanceKey>(64);
        readonly List<NativeMatrixUpdate> m_UpdateNativeScratch = new List<NativeMatrixUpdate>(64);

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
        readonly List<GameObject> m_Roots = new List<GameObject>(64);
        readonly List<MeshRenderer> m_Renderers = new List<MeshRenderer>(128);
        GameObject m_PersistentSceneAnchor;

        int m_SyncedStructural = -1;
        ulong m_SyncedTransform = ulong.MaxValue;
        int m_SyncedSceneRootCount = -1;
        int m_NextFakeHandle = 1;
#if UNITY_EDITOR
        static int s_MeshImportEpoch;
        int m_SyncedMeshImportEpoch;
#endif
        bool m_NativeStructureDirty = true;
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
            SceneManager.sceneLoaded += OnSceneLoaded;
            SceneManager.sceneUnloaded += OnSceneUnloaded;
#if UNITY_EDITOR
            ObjectChangeEvents.changesPublished += OnObjectChangesPublished;
            m_SyncedMeshImportEpoch = s_MeshImportEpoch;
#endif
        }

        void OnSceneLoaded(Scene scene, LoadSceneMode mode) => m_NativeStructureDirty = true;
        void OnSceneUnloaded(Scene scene) => m_NativeStructureDirty = true;
#if UNITY_EDITOR
        void OnObjectChangesPublished(ref ObjectChangeEventStream stream) => m_NativeStructureDirty = true;
#endif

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

        internal void CollectGeometry(MeshWorld world)
        {
            SyncInternal(world);
            m_CollectedGeometry.Clear();
            foreach (KeyValuePair<CustomInstanceKey, TrackedCustomInstance> pair in m_CustomInstances)
            {
                TrackedCustomInstance inst = pair.Value;
                m_CollectedGeometry.Add(new GeometryInstance(pair.Key.entityHandle, false, inst.mesh, inst.section, inst.matrix, inst.slot, inst.caster));
            }
            foreach (KeyValuePair<NativeInstanceKey, TrackedNativeInstance> pair in m_NativeInstances)
            {
                TrackedNativeInstance inst = pair.Value;
                if (!inst.active)
                {
                    continue;
                }
                m_CollectedGeometry.Add(new GeometryInstance(pair.Key.rendererId, true, inst.mesh, inst.subMesh, inst.matrix, inst.slot, inst.caster));
            }
        }

        public void SyncGeometry(MeshWorld world)
        {
            if (!IsReady)
            {
                return;
            }
            SyncInternal(world);
        }

        void SyncInternal(MeshWorld world)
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
            anyMutation |= SyncNativeInstances();

            int activeNative = 0;
            foreach (TrackedNativeInstance inst in m_NativeInstances.Values)
            {
                if (inst.active)
                {
                    activeNative++;
                }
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
            if (m_CustomInstances.Count == 0 && m_NativeInstances.Count == 0)
            {
                return false;
            }
            m_Accel?.ClearInstances();
            ClearCount++;
            foreach (TrackedCustomInstance instance in m_CustomInstances.Values)
            {
                m_RetiredInstanceSlots.Add(instance.slot);
            }
            foreach (TrackedNativeInstance instance in m_NativeInstances.Values)
            {
                if (instance.active)
                {
                    m_RetiredInstanceSlots.Add(instance.slot);
                }
            }
            m_CustomInstances.Clear();
            m_NativeInstances.Clear();
            m_SyncedStructural = -1;
            m_SyncedTransform = ulong.MaxValue;
            m_NativeStructureDirty = true;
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
                    bool caster = (entityRecord.desc.flags & EMeshEntityFlags.AffectIndirect) != 0;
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
                                if (existing.caster != caster || !existing.record.Equals(record))
                                {
                                    UpdateAccelRecord(existing.accelHandle, existing.slot, caster, in record);
                                    existing.caster = caster;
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
                                int replacementHandle = AddAccelInstance(mesh, section.submesh, in matrix, caster, in record, out int replacementSlot);
                                IncrementalAddCount++;
                                mutated = true;
                                m_CustomInstances[key] = new TrackedCustomInstance
                                {
                                    accelHandle = replacementHandle,
                                    slot = replacementSlot,
                                    caster = caster,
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
                            int newHandle = AddAccelInstance(mesh, section.submesh, in matrix, caster, in record, out int newSlot);
                            IncrementalAddCount++;
                            mutated = true;
                            m_CustomInstances.Add(key, new TrackedCustomInstance
                            {
                                accelHandle = newHandle,
                                slot = newSlot,
                                caster = caster,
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

        bool SyncNativeInstances()
        {
            int rootCount = CountLoadedSceneRoots();
            bool fullScan = m_NativeStructureDirty || Application.isPlaying || rootCount != m_SyncedSceneRootCount;
            if (!fullScan)
            {
                m_RefreshNativeScratch.Clear();
                m_RemoveNativeScratch.Clear();
                m_UpdateNativeScratch.Clear();
                bool meshChanged = false;

                foreach (KeyValuePair<NativeInstanceKey, TrackedNativeInstance> pair in m_NativeInstances)
                {
                    TrackedNativeInstance inst = pair.Value;
                    if (inst.renderer == null || inst.filter == null)
                    {
                        m_RemoveNativeScratch.Add(pair.Key);
                        continue;
                    }

                    Mesh currentMesh = inst.filter.sharedMesh;
                    if (!ReferenceEquals(currentMesh, inst.mesh))
                    {
                        meshChanged = true;
                        break;
                    }

                    bool shouldBeActive = inst.renderer.gameObject.activeInHierarchy
                        && inst.renderer.enabled
                        && !inst.renderer.forceRenderingOff
                        && currentMesh != null
                        && inst.subMesh < currentMesh.subMeshCount;

                    if (shouldBeActive != inst.active)
                    {
                        m_RefreshNativeScratch.Add(pair.Key);
                        continue;
                    }

                    // A changed caster membership or filter (static flag, shadow casting mode, layer) goes through a full scan.
                    if (shouldBeActive)
                    {
                        NativeRecord(inst.renderer, out bool caster, out RayTracingInstanceRecord record);
                        if (caster != inst.caster || !record.Equals(inst.record))
                        {
                            meshChanged = true;
                            break;
                        }
                    }

                    if (shouldBeActive)
                    {
                        Matrix4x4 nextMatrix = inst.renderer.localToWorldMatrix;
                        if (!inst.matrix.Equals(nextMatrix))
                        {
                            m_UpdateNativeScratch.Add(new NativeMatrixUpdate(pair.Key, in nextMatrix));
                        }
                    }
                }

                if (!meshChanged)
                {
                    bool mutated = false;
                    for (int i = 0; i < m_RemoveNativeScratch.Count; ++i)
                    {
                        NativeInstanceKey deadKey = m_RemoveNativeScratch[i];
                        TrackedNativeInstance inst = m_NativeInstances[deadKey];
                        if (inst.active)
                        {
                            RemoveAccelInstance(inst.accelHandle, inst.slot);
                            IncrementalRemoveCount++;
                            mutated = true;
                        }
                        m_NativeInstances.Remove(deadKey);
                    }
                    for (int i = 0; i < m_RefreshNativeScratch.Count; ++i)
                    {
                        NativeInstanceKey key = m_RefreshNativeScratch[i];
                        TrackedNativeInstance inst = m_NativeInstances[key];
                        if (inst.active)
                        {
                            RemoveAccelInstance(inst.accelHandle, inst.slot);
                            inst.active = false;
                            IncrementalRemoveCount++;
                        }
                        else
                        {
                            Matrix4x4 matrix = inst.renderer.localToWorldMatrix;
                            NativeRecord(inst.renderer, out inst.caster, out inst.record);
                            inst.accelHandle = AddAccelInstance(inst.mesh, inst.subMesh, in matrix, inst.caster, in inst.record, out inst.slot);
                            inst.active = true;
                            inst.matrix = matrix;
                            IncrementalAddCount++;
                        }
                        m_NativeInstances[key] = inst;
                        mutated = true;
                    }
                    for (int i = 0; i < m_UpdateNativeScratch.Count; ++i)
                    {
                        NativeMatrixUpdate update = m_UpdateNativeScratch[i];
                        TrackedNativeInstance inst = m_NativeInstances[update.key];
                        UpdateAccelTransform(inst.accelHandle, in update.matrix);
                        inst.matrix = update.matrix;
                        m_NativeInstances[update.key] = inst;
                        IncrementalUpdateCount++;
                        mutated = true;
                    }
                    return mutated;
                }
            }

            m_SeenNativeKeys.Clear();
            bool changed = false;
            for (int i = 0; i < SceneManager.sceneCount; ++i)
            {
                changed |= CollectNativeSceneIncremental(SceneManager.GetSceneAt(i));
            }
            if (Application.isPlaying)
            {
                // Unity excludes its persistent scene from SceneManager.sceneCount; keep one owned handle into it.
                if (m_PersistentSceneAnchor == null)
                {
                    m_PersistentSceneAnchor = new GameObject("Infinity RT Scene Scope") { hideFlags = HideFlags.HideAndDontSave };
                    UnityEngine.Object.DontDestroyOnLoad(m_PersistentSceneAnchor);
                }
                changed |= CollectNativeSceneIncremental(m_PersistentSceneAnchor.scene);
            }

            m_RemoveNativeScratch.Clear();
            foreach (NativeInstanceKey key in m_NativeInstances.Keys)
            {
                if (!m_SeenNativeKeys.Contains(key))
                {
                    m_RemoveNativeScratch.Add(key);
                }
            }
            for (int i = 0; i < m_RemoveNativeScratch.Count; ++i)
            {
                NativeInstanceKey deadKey = m_RemoveNativeScratch[i];
                TrackedNativeInstance removed = m_NativeInstances[deadKey];
                if (removed.active)
                {
                    RemoveAccelInstance(removed.accelHandle, removed.slot);
                    IncrementalRemoveCount++;
                    changed = true;
                }
                m_NativeInstances.Remove(deadKey);
            }

            m_NativeStructureDirty = false;
            m_SyncedSceneRootCount = rootCount;
            return changed;
        }

        bool CollectNativeSceneIncremental(Scene scene)
        {
            if (!scene.IsValid() || !scene.isLoaded)
            {
                return false;
            }

            bool changed = false;
            m_Roots.Clear();
            if (m_Roots.Capacity < scene.rootCount)
            {
                m_Roots.Capacity = scene.rootCount;
            }
            scene.GetRootGameObjects(m_Roots);
            for (int r = 0; r < m_Roots.Count; ++r)
            {
                m_Roots[r].GetComponentsInChildren(false, m_Renderers);
                for (int j = 0; j < m_Renderers.Count; ++j)
                {
                    MeshRenderer renderer = m_Renderers[j];
                    if (renderer == null || !renderer.TryGetComponent(out MeshFilter filter))
                    {
                        continue;
                    }
                    Mesh mesh = filter.sharedMesh;
                    if (mesh == null || !mesh.HasVertexAttribute(VertexAttribute.Position))
                    {
                        continue;
                    }

                    bool isActiveAndVisible = renderer.gameObject.activeInHierarchy && renderer.enabled && !renderer.forceRenderingOff;
                    ulong owner = UnityEntityId.ToUInt64(renderer);
                    Matrix4x4 matrix = renderer.localToWorldMatrix;
                    NativeRecord(renderer, out bool caster, out RayTracingInstanceRecord record);

                    for (int section = 0; section < mesh.subMeshCount; ++section)
                    {
                        var key = new NativeInstanceKey(owner, section);
                        m_SeenNativeKeys.Add(key);

                        if (m_NativeInstances.TryGetValue(key, out TrackedNativeInstance existing))
                        {
                            if (!ReferenceEquals(existing.mesh, mesh))
                            {
                                if (existing.active)
                                {
                                    RemoveAccelInstance(existing.accelHandle, existing.slot);
                                    IncrementalRemoveCount++;
                                    changed = true;
                                }
                                int slot = -1;
                                int handle = isActiveAndVisible ? AddAccelInstance(mesh, section, in matrix, caster, in record, out slot) : 0;
                                if (isActiveAndVisible)
                                {
                                    IncrementalAddCount++;
                                    changed = true;
                                }
                                m_NativeInstances[key] = new TrackedNativeInstance
                                {
                                    accelHandle = handle,
                                    slot = slot,
                                    caster = caster,
                                    record = record,
                                    active = isActiveAndVisible,
                                    renderer = renderer,
                                    filter = filter,
                                    mesh = mesh,
                                    subMesh = section,
                                    matrix = matrix
                                };
                            }
                            else if (existing.active != isActiveAndVisible)
                            {
                                if (isActiveAndVisible)
                                {
                                    existing.accelHandle = AddAccelInstance(mesh, section, in matrix, caster, in record, out existing.slot);
                                    existing.caster = caster;
                                    existing.record = record;
                                    existing.active = true;
                                    existing.matrix = matrix;
                                    IncrementalAddCount++;
                                }
                                else
                                {
                                    RemoveAccelInstance(existing.accelHandle, existing.slot);
                                    existing.active = false;
                                    IncrementalRemoveCount++;
                                }
                                existing.renderer = renderer;
                                existing.filter = filter;
                                m_NativeInstances[key] = existing;
                                changed = true;
                            }
                            else if (isActiveAndVisible && (existing.caster != caster || !existing.record.Equals(record)))
                            {
                                UpdateAccelRecord(existing.accelHandle, existing.slot, caster, in record);
                                existing.caster = caster;
                                existing.record = record;
                                if (!existing.matrix.Equals(matrix))
                                {
                                    UpdateAccelTransform(existing.accelHandle, in matrix);
                                    existing.matrix = matrix;
                                }
                                m_NativeInstances[key] = existing;
                                IncrementalUpdateCount++;
                                changed = true;
                            }
                            else if (isActiveAndVisible && !existing.matrix.Equals(matrix))
                            {
                                UpdateAccelTransform(existing.accelHandle, in matrix);
                                existing.matrix = matrix;
                                m_NativeInstances[key] = existing;
                                IncrementalUpdateCount++;
                                changed = true;
                            }
                        }
                        else
                        {
                            int slot = -1;
                            int handle = isActiveAndVisible ? AddAccelInstance(mesh, section, in matrix, caster, in record, out slot) : 0;
                            if (isActiveAndVisible)
                            {
                                IncrementalAddCount++;
                                changed = true;
                            }
                            m_NativeInstances.Add(key, new TrackedNativeInstance
                            {
                                accelHandle = handle,
                                slot = slot,
                                caster = caster,
                                record = record,
                                active = isActiveAndVisible,
                                renderer = renderer,
                                filter = filter,
                                mesh = mesh,
                                subMesh = section,
                                matrix = matrix
                            });
                        }
                    }
                }
            }
            return changed;
        }

        static int CountLoadedSceneRoots()
        {
            int total = 0;
            for (int i = 0; i < SceneManager.sceneCount; ++i)
            {
                Scene scene = SceneManager.GetSceneAt(i);
                if (scene.IsValid() && scene.isLoaded)
                {
                    total += scene.rootCount;
                }
            }
            return total;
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

        // A native renderer is a global illumination caster when it is a static shadow caster that casts shadows; its record
        // carries its layer and rendering layers.
        static void NativeRecord(MeshRenderer renderer, out bool caster, out RayTracingInstanceRecord record)
        {
            caster = renderer.staticShadowCaster && renderer.shadowCastingMode != ShadowCastingMode.Off;
            record = RayTracingInstanceRecord.Create(renderer.gameObject.layer, renderer.renderingLayerMask);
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

        int AddAccelInstance(Mesh mesh, int subMesh, in Matrix4x4 matrix, bool caster, in RayTracingInstanceRecord record, out int slot)
        {
            slot = AllocateInstanceSlot(record);
            if (m_Accel == null)
            {
                return m_NextFakeHandle++;
            }
            var desc = new MeshInstanceDesc(mesh, subMesh)
            {
                localToWorldMatrix = matrix,
                mask = RayTracingInstanceRecord.InstanceMask(caster),
                instanceID = (uint)slot,
                opaqueGeometry = true
            };
            return m_Accel.AddInstance(desc);
        }

        void UpdateAccelRecord(int handle, int slot, bool caster, in RayTracingInstanceRecord record)
        {
            m_InstanceRecords[slot] = record;
            m_InstanceRecordsDirty = true;
            if (m_Accel != null)
            {
                m_Accel.UpdateInstanceMask(handle, RayTracingInstanceRecord.InstanceMask(caster));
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
            SceneManager.sceneLoaded -= OnSceneLoaded;
            SceneManager.sceneUnloaded -= OnSceneUnloaded;
#if UNITY_EDITOR
            ObjectChangeEvents.changesPublished -= OnObjectChangesPublished;
#endif

            if (m_PersistentSceneAnchor != null)
            {
                if (Application.isPlaying)
                {
                    UnityEngine.Object.Destroy(m_PersistentSceneAnchor);
                }
                else
                {
                    UnityEngine.Object.DestroyImmediate(m_PersistentSceneAnchor);
                }
                m_PersistentSceneAnchor = null;
            }

            m_CustomInstances.Clear();
            m_NativeInstances.Clear();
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
