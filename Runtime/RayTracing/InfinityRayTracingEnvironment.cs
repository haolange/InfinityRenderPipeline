using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.UnifiedRayTracing;
using UnityEngine.SceneManagement;
using InfinityTech.Rendering.MaterialPipeline;
using InfinityTech.Core;
using InfinityTech.Core.Geometry;
using InfinityTech.Rendering.GlobalIllumination;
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
        private const string VisibilityShaderPath = InfinityRenderPipelineGlobalSettings.PackagePath + "/" + InfinityRenderPipelineRayTracingShaders.VisibilityRTAOPath;
        private const string NoInstancesReason = "URT accel has no mesh instances.";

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

        private readonly struct CustomInstanceKey : IEquatable<CustomInstanceKey>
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
        private struct TrackedCustomInstance
        {
            public int accelHandle;
            // The instance's slot in the instance table, which is also its instance ID.
            public int slot;
            // Its section's entry in the geometry table; -1 when the section has no geometry.
            public int geometry;
            public uint mask;
            public RayTracingInstanceRecord record;
            public int entityIndex;
            public ulong meshId;
            public Mesh mesh;
            public int section;
            public Matrix4x4 matrix;
        }

        private readonly struct CustomMatrixUpdate
        {
            public readonly CustomInstanceKey key;
            public readonly Matrix4x4 matrix;

            public CustomMatrixUpdate(CustomInstanceKey key, in Matrix4x4 matrix)
            {
                this.key = key;
                this.matrix = matrix;
            }
        }

        private readonly ResourcePool m_ResourcePool;
        private RayTracingContext m_Context;
        private RayTracingResources m_Resources;
        private IRayTracingAccelStruct m_Accel;
        private IRayTracingShader m_Shader;
        // The global illumination Ray visibility producer; null when its shader is missing (that backend is then not ready).
        private IRayTracingShader m_GlobalIlluminationVisibilityShader;
        private IRayTracingShader m_GlobalIlluminationTransportShader;
        private BufferHandle m_GlobalIlluminationTraceScratchHandle;
        private BufferHandle m_GlobalIlluminationTransportScratchHandle;
        private GraphicsBuffer m_FallbackGlobalIlluminationTransportScratch;
        private GraphicsBuffer m_FallbackGlobalIlluminationTraceScratch;

        private BufferHandle m_BuildScratchBufferHandle;
        private BufferHandle m_TraceScratchBufferHandle;
        private readonly List<BufferHandle> m_RetiredScratchBufferHandles = new List<BufferHandle>(4);
        private GraphicsBuffer m_FallbackBuildScratch;
        private GraphicsBuffer m_FallbackTraceScratch;

        private readonly Dictionary<ulong, Mesh> m_MeshCache = new Dictionary<ulong, Mesh>(128);
        private readonly Dictionary<CustomInstanceKey, TrackedCustomInstance> m_CustomInstances = new Dictionary<CustomInstanceKey, TrackedCustomInstance>(128);
        private readonly HashSet<CustomInstanceKey> m_SeenCustomKeys = new HashSet<CustomInstanceKey>();
        private readonly List<CustomInstanceKey> m_RemoveCustomScratch = new List<CustomInstanceKey>(64);
        private readonly List<CustomMatrixUpdate> m_UpdateCustomScratch = new List<CustomMatrixUpdate>(64);

        // Per slot of the scene's NativeRendererTable: the table versions this environment last applied and the instances (one
        // per submesh) it holds for that renderer.
        private struct TrackedNativeSection
        {
            public int subMesh;
            public int accelHandle;
            // The instance's slot in the instance table, which is also its instance ID.
            public int slot;
            // The submesh's entry in the geometry table; -1 when it has no geometry.
            public int geometry;
            public RayTracingInstanceRecord record;
        }

        private sealed class TrackedNativeRenderer
        {
            public uint generation;
            public int contentVersion, recordVersion, poseVersion, materialVersion;
            public bool present;
            public ulong owner;
            public Mesh mesh;
            public Matrix4x4 matrix;
            public uint mask;
            public readonly List<TrackedNativeSection> sections = new List<TrackedNativeSection>(2);
        }

        private readonly List<TrackedNativeRenderer> m_NativeRenderers = new List<TrackedNativeRenderer>(256);

        // The instance table (RayTracingInstanceRecord by instance ID) and the instance transforms (by the same slot). A removed
        // instance's slot is reused only after the reuse fence of the frame that removed it, since in-flight frames may still
        // trace the old structure.
        private NativeList<RayTracingInstanceRecord> m_InstanceRecords = new NativeList<RayTracingInstanceRecord>(256, Allocator.Persistent);
        private NativeList<RayTracingInstanceTransform> m_InstanceTransforms = new NativeList<RayTracingInstanceTransform>(256, Allocator.Persistent);
        private readonly List<int> m_FreeInstanceSlots = new List<int>(64);
        private readonly List<int> m_RetiredInstanceSlots = new List<int>(64);
        private BufferHandle m_InstanceRecordBufferHandle;
        private BufferHandle m_InstanceTransformBufferHandle;
        private readonly List<BufferHandle> m_RetiredInstanceBufferHandles = new List<BufferHandle>(2);
        private bool m_InstanceRecordsDirty;
        // The slots [first, end) whose transforms changed since the last queued upload. The transform upload is one range: an
        // acceleration structure build after a pose change already uploads every instance's descriptor.
        private int m_DirtyTransformFirst = int.MaxValue;
        private int m_DirtyTransformEnd;
        // What the queued upload carried, dirty again when its frame is not accepted.
        private bool m_InstanceUploadQueued;
        private bool m_QueuedRecords;
        private int m_QueuedTransformFirst = int.MaxValue;
        private int m_QueuedTransformEnd;
        private readonly InstanceUploadObserver m_InstanceUploadObserver;

        // The object-space triangles of every section an instance uses.
        private readonly RayTracingGeometryTable m_GeometryTable;
        // The material constants read during one sync, by the material's entity ID (0: no material). Records are built from a
        // material's state when they are built: a material is read once per sync that builds a record from it.
        private readonly Dictionary<ulong, RayTracingMaterialConstants> m_MaterialConstants = new Dictionary<ulong, RayTracingMaterialConstants>(64);
        // This environment's cursor into MaterialChanges: a later change rebuilds every record.
        private int m_MaterialChangeCursor;
        // The world boxes of the transport instances whose material constants the last sync changed in place, whether each is
        // cooked geometry, and whether a ray now reads it as another kind of source; an instance that is new or left is not a material edit.
        private readonly List<(BoundingBox box, bool cookedGeometry, bool changesSources)> m_MaterialEdits = new List<(BoundingBox, bool, bool)>(16);

        private readonly List<GeometryInstance> m_CollectedGeometry = new List<GeometryInstance>(128);

        private int m_SyncedStructural = -1;
        private ulong m_SyncedTransform = ulong.MaxValue;
        private int m_NextFakeHandle = 1;
#if UNITY_EDITOR
        private static int s_MeshImportEpoch;
        private int m_SyncedMeshImportEpoch;
#endif
        private int m_InstanceCount;
        private bool m_NeedsBuild;
        private bool m_BuildQueued;
        private bool m_Disposed;

        internal IReadOnlyList<GeometryInstance> Geometry => m_CollectedGeometry;
        // The instance table changed since its last upload.
        internal bool InstanceRecordsDirty => m_InstanceRecordsDirty;
        internal NativeArray<RayTracingInstanceRecord> InstanceRecords => m_InstanceRecords.AsArray();
        internal NativeArray<RayTracingInstanceTransform> InstanceTransforms => m_InstanceTransforms.AsArray();
        // The slots whose transforms changed since their last upload: first and count (0 when none).
        internal int DirtyTransformFirst => m_DirtyTransformEnd > m_DirtyTransformFirst ? m_DirtyTransformFirst : 0;
        internal int DirtyTransformCount => m_DirtyTransformEnd > m_DirtyTransformFirst ? m_DirtyTransformEnd - m_DirtyTransformFirst : 0;
        internal RayTracingGeometryTable GeometryTable => m_GeometryTable;
        // The last sync's material edits of transport geometry.
        internal List<(BoundingBox box, bool cookedGeometry, bool changesSources)> MaterialEdits => m_MaterialEdits;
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
        // The global illumination runtime transport producer (GlobalIlluminationTransport.urtshader).
        public IRayTracingShader GlobalIlluminationTransportShader => m_GlobalIlluminationTransportShader;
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
            m_GeometryTable = new RayTracingGeometryTable(resourcePool);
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

        private bool LoadResources()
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

        private void CreateContext(RayTracingBackend backend)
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
                // The global illumination runtime transport producer; without its asset runtime transport is not ready.
                UnityEngine.Object transportAsset = rtShaders == null ? null : backend == RayTracingBackend.Hardware
                    ? (UnityEngine.Object)rtShaders.globalIlluminationTransportRayTracingShader
                    : rtShaders.globalIlluminationTransportComputeShader;
                if (transportAsset != null)
                {
                    m_GlobalIlluminationTransportShader = m_Context.CreateRayTracingShader(transportAsset);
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

        internal void SyncGeometry(MeshWorld world, NativeRendererTable natives)
        {
            if (!IsReady)
            {
                return;
            }
            SyncInternal(world, natives);
        }

        private void SyncInternal(MeshWorld world, NativeRendererTable natives)
        {
            IncrementalAddCount = 0;
            IncrementalUpdateCount = 0;
            IncrementalRemoveCount = 0;
            m_MaterialEdits.Clear();

            bool anyMutation = false;
            if (m_MaterialConstants.Count > 0)
            {
                m_MaterialConstants.Clear();
            }
            bool rebuildRecords = false;
#if UNITY_EDITOR
            if (m_SyncedMeshImportEpoch != s_MeshImportEpoch)
            {
                anyMutation = ReleaseInstancesAfterMeshImport();
                m_SyncedMeshImportEpoch = s_MeshImportEpoch;
            }
#endif
            // A changed material changes the constants records carry (MaterialChanges, read from this environment's cursor):
            // every entity is scanned again and every native renderer's records built again.
            if (MaterialChanges.revision != m_MaterialChangeCursor)
            {
                m_MaterialChangeCursor = MaterialChanges.revision;
                m_SyncedStructural = -1;
                rebuildRecords = true;
            }
            anyMutation |= RemoveDestroyedMeshInstances();
            anyMutation |= SyncCustomInstances(world);
            anyMutation |= SyncNativeInstances(natives, rebuildRecords);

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

        // Unity's hardware acceleration structure can remove instances when their Mesh is destroyed and reuse those handles
        // immediately. Their records, slots and geometry references go before either collector adds replacement instances.
        private bool RemoveDestroyedMeshInstances()
        {
            bool mutated = false;
            m_RemoveCustomScratch.Clear();
            foreach (KeyValuePair<CustomInstanceKey, TrackedCustomInstance> pair in m_CustomInstances)
            {
                if (pair.Value.mesh == null)
                {
                    m_RemoveCustomScratch.Add(pair.Key);
                }
            }
            for (int i = 0; i < m_RemoveCustomScratch.Count; ++i)
            {
                CustomInstanceKey key = m_RemoveCustomScratch[i];
                TrackedCustomInstance instance = m_CustomInstances[key];
                RemoveAccelInstance(instance.accelHandle, instance.slot, instance.geometry);
                m_MeshCache.Remove(instance.meshId);
                m_CustomInstances.Remove(key);
                IncrementalRemoveCount++;
                mutated = true;
            }
            if (m_RemoveCustomScratch.Count > 0)
            {
                m_SyncedStructural = -1;
            }

            foreach (TrackedNativeRenderer native in m_NativeRenderers)
            {
                if (native.present && native.mesh == null)
                {
                    RemoveNativeInstances(native);
                    mutated = true;
                }
            }
            return mutated;
        }

        private void RemoveNativeInstances(TrackedNativeRenderer native)
        {
            foreach (TrackedNativeSection section in native.sections)
            {
                RemoveAccelInstance(section.accelHandle, section.slot, section.geometry);
                IncrementalRemoveCount++;
            }
            native.sections.Clear();
            native.present = false;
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

        private bool ReleaseInstancesAfterMeshImport()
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
                m_GeometryTable.Release(instance.geometry);
            }
            foreach (TrackedNativeRenderer native in m_NativeRenderers)
            {
                foreach (TrackedNativeSection section in native.sections)
                {
                    m_RetiredInstanceSlots.Add(section.slot);
                    m_GeometryTable.Release(section.geometry);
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

        private bool SyncCustomInstances(MeshWorld world)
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
                NativeArray<MeshMaterial> materials = world.materials;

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
                    bool dynamic = world.entityToDynamic[entity] >= 0;
                    uint mask = RayTracingInstanceRecord.InstanceMask(entityRecord.desc.flags, dynamic);
                    RayTracingInstanceRecord ownerRecord = RayTracingInstanceRecord.Create(math.tzcnt(entityRecord.desc.layerMask), entityRecord.desc.renderingLayerMask,
                        RayTracingInstanceRecord.IsCookedGeometry(entityRecord.desc.flags, dynamic));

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
                        uint surfelOwner = SurfelOwner.Of(entityRecord.desc.ownerId, section.submesh);
                        RayTracingMaterialConstants material = ResolveMaterialConstants(element.materialIndex >= 0 ? materials[element.materialIndex].materialId : 0ul, null);

                        if (m_CustomInstances.TryGetValue(key, out TrackedCustomInstance existing))
                        {
                            if (existing.meshId == section.meshId && existing.section == section.submesh && ReferenceEquals(existing.mesh, mesh))
                            {
                                existing.entityIndex = entity;
                                RayTracingInstanceRecord record = SectionRecord(ownerRecord, surfelOwner, existing.geometry, material);
                                if (existing.mask != mask || !existing.record.Equals(record))
                                {
                                    // The structure holds the mask only: a changed record alone is an upload, not a build.
                                    mutated |= existing.mask != mask;
                                    UpdateAccelRecord(existing.accelHandle, existing.slot, mask, in record);
                                    CollectMaterialEdit(existing.record, record, mask, mesh, matrix);
                                    existing.mask = mask;
                                    existing.record = record;
                                    IncrementalUpdateCount++;
                                }
                                if (!existing.matrix.Equals(matrix))
                                {
                                    UpdateAccelTransform(existing.accelHandle, existing.slot, in matrix);
                                    existing.matrix = matrix;
                                    IncrementalUpdateCount++;
                                    mutated = true;
                                }
                                m_CustomInstances[key] = existing;
                            }
                            else
                            {
                                RemoveAccelInstance(existing.accelHandle, existing.slot, existing.geometry);
                                IncrementalRemoveCount++;
                                int replacementGeometry = m_GeometryTable.Acquire(mesh, section.submesh);
                                RayTracingInstanceRecord record = SectionRecord(ownerRecord, surfelOwner, replacementGeometry, material);
                                int replacementHandle = AddAccelInstance(mesh, section.submesh, in matrix, mask, in record, out int replacementSlot);
                                IncrementalAddCount++;
                                mutated = true;
                                m_CustomInstances[key] = new TrackedCustomInstance
                                {
                                    accelHandle = replacementHandle,
                                    slot = replacementSlot,
                                    geometry = replacementGeometry,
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
                            int newGeometry = m_GeometryTable.Acquire(mesh, section.submesh);
                            RayTracingInstanceRecord record = SectionRecord(ownerRecord, surfelOwner, newGeometry, material);
                            int newHandle = AddAccelInstance(mesh, section.submesh, in matrix, mask, in record, out int newSlot);
                            IncrementalAddCount++;
                            mutated = true;
                            m_CustomInstances.Add(key, new TrackedCustomInstance
                            {
                                accelHandle = newHandle,
                                slot = newSlot,
                                geometry = newGeometry,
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
                    RemoveAccelInstance(removed.accelHandle, removed.slot, removed.geometry);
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
                UpdateAccelTransform(inst.accelHandle, inst.slot, in update.matrix);
                inst.matrix = update.matrix;
                m_CustomInstances[update.key] = inst;
                IncrementalUpdateCount++;
                mutated = true;
            }
            m_SyncedTransform = transformRev;
            return mutated;
        }

        // Applies the table's changes since this environment last read it: a renderer that appeared, disappeared or changed
        // its mesh or active state has its instances removed and added again, a changed caster record or material list builds
        // the instances' records and masks again in place (rebuildRecords: every renderer's), a moved one updates their
        // transforms.
        private bool SyncNativeInstances(NativeRendererTable natives, bool rebuildRecords)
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
                    RemoveNativeInstances(tracked);
                    mutated = true;
                }
                if (want && !tracked.present)
                {
                    NativeRecord(entry, out tracked.mask, out RayTracingInstanceRecord ownerRecord);
                    tracked.owner = entry.id;
                    tracked.mesh = entry.mesh;
                    tracked.matrix = entry.localToWorld;
                    for (int subMesh = 0; subMesh < entry.mesh.subMeshCount; ++subMesh)
                    {
                        int geometry = m_GeometryTable.Acquire(entry.mesh, subMesh);
                        RayTracingInstanceRecord record = SectionRecord(ownerRecord, SurfelOwner.Of(entry.id, subMesh), geometry, NativeSectionMaterial(entry, subMesh));
                        int handle = AddAccelInstance(entry.mesh, subMesh, in tracked.matrix, tracked.mask, in record, out int instanceSlot);
                        tracked.sections.Add(new TrackedNativeSection { subMesh = subMesh, accelHandle = handle, slot = instanceSlot, geometry = geometry, record = record });
                        IncrementalAddCount++;
                    }
                    tracked.present = true;
                    mutated = true;
                }
                else if (want)
                {
                    if (rebuildRecords || tracked.recordVersion != entry.recordVersion || tracked.materialVersion != entry.materialVersion)
                    {
                        NativeRecord(entry, out uint mask, out RayTracingInstanceRecord ownerRecord);
                        // The structure holds the mask only: a changed record alone is an upload, not a build.
                        bool maskChanged = mask != tracked.mask;
                        tracked.mask = mask;
                        mutated |= maskChanged;
                        for (int i = 0; i < tracked.sections.Count; ++i)
                        {
                            TrackedNativeSection section = tracked.sections[i];
                            RayTracingInstanceRecord record = SectionRecord(ownerRecord, section.record.surfelOwner, section.geometry, NativeSectionMaterial(entry, section.subMesh));
                            if (maskChanged || !record.Equals(section.record))
                            {
                                CollectMaterialEdit(section.record, record, mask, entry.mesh, entry.localToWorld);
                                section.record = record;
                                tracked.sections[i] = section;
                                UpdateAccelRecord(section.accelHandle, section.slot, mask, in record);
                            }
                        }
                    }
                    if (tracked.poseVersion != entry.poseVersion && !tracked.matrix.Equals(entry.localToWorld))
                    {
                        tracked.matrix = entry.localToWorld;
                        foreach (TrackedNativeSection section in tracked.sections)
                        {
                            UpdateAccelTransform(section.accelHandle, section.slot, in tracked.matrix);
                            IncrementalUpdateCount++;
                        }
                        mutated = true;
                    }
                }
                tracked.generation = entry.generation;
                tracked.contentVersion = entry.contentVersion;
                tracked.recordVersion = entry.recordVersion;
                tracked.poseVersion = entry.poseVersion;
                tracked.materialVersion = entry.materialVersion;
            }
            return mutated;
        }

        private void CollectMaterialEdit(in RayTracingInstanceRecord previous, in RayTracingInstanceRecord current, uint mask, Mesh mesh, in Matrix4x4 localToWorld)
        {
            if ((mask & RayTracingInstanceRecord.TransportMask) != 0 && !current.HasMaterialOf(previous))
            {
                m_MaterialEdits.Add((BoundingBox.Transform(mesh.bounds, localToWorld), (current.flags & RayTracingInstanceRecord.CookedGeometryFlag) != 0,
                    !current.ReadsAsSourceLike(previous)));
            }
        }

        // A native renderer that casts shadows occludes light visibility for global illumination, statically when it is a
        // static shadow caster, which is also the transport geometry the bake cooks; its record carries its layer and
        // rendering layers and whether the bake cooks it.
        private static void NativeRecord(in NativeRenderer entry, out uint mask, out RayTracingInstanceRecord record)
        {
            bool shadows = entry.castsShadow;
            bool cooked = entry.staticShadowCaster && shadows;
            mask = RayTracingInstanceRecord.InstanceMask(cooked, shadows, !entry.staticShadowCaster);
            record = RayTracingInstanceRecord.Create(entry.layer, entry.renderingLayers, cooked);
        }

        // A submesh draws with the renderer's material of its index, the last one past the end, as the bake reads it.
        private RayTracingMaterialConstants NativeSectionMaterial(in NativeRenderer entry, int subMesh)
        {
            Material[] materials = entry.materials;
            Material material = materials != null && materials.Length > 0 ? materials[Mathf.Min(subMesh, materials.Length - 1)] : null;
            return ResolveMaterialConstants(UnityEntityId.ToUInt64(material), material);
        }

        // A material's constants, read once per sync; material is null when only its entity ID is known.
        private RayTracingMaterialConstants ResolveMaterialConstants(ulong materialId, Material material)
        {
            if (!m_MaterialConstants.TryGetValue(materialId, out RayTracingMaterialConstants constants))
            {
                if (ReferenceEquals(material, null) && materialId != 0)
                {
                    material = UnityEntityId.ToObject<Material>(materialId);
                }
                constants = RayTracingMaterialConstants.Resolve(material);
                m_MaterialConstants.Add(materialId, constants);
            }
            return constants;
        }

        // One section's record: its owner's record with the section's surfel owner, geometry ranges and material constants.
        private RayTracingInstanceRecord SectionRecord(in RayTracingInstanceRecord ownerRecord, uint surfelOwner, int geometry, in RayTracingMaterialConstants material)
        {
            m_GeometryTable.GetBases(geometry, out uint vertexBase, out uint indexBase);
            return ownerRecord.WithSection(surfelOwner, vertexBase, indexBase, material);
        }

        private Mesh ResolveCachedMesh(ulong meshUnityId)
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

        private int AllocateInstanceSlot(in RayTracingInstanceRecord record, in Matrix4x4 matrix)
        {
            int slot;
            RayTracingInstanceTransform transform = RayTracingInstanceTransform.FromMatrix(matrix);
            if (m_FreeInstanceSlots.Count > 0)
            {
                slot = m_FreeInstanceSlots[m_FreeInstanceSlots.Count - 1];
                m_FreeInstanceSlots.RemoveAt(m_FreeInstanceSlots.Count - 1);
                m_InstanceRecords[slot] = record;
                m_InstanceTransforms[slot] = transform;
            }
            else
            {
                slot = m_InstanceRecords.Length;
                m_InstanceRecords.Add(record);
                m_InstanceTransforms.Add(transform);
            }
            m_InstanceRecordsDirty = true;
            MarkTransformsDirty(slot, slot + 1);
            return slot;
        }

        private void MarkTransformsDirty(int first, int end)
        {
            if (end > first)
            {
                m_DirtyTransformFirst = Mathf.Min(m_DirtyTransformFirst, first);
                m_DirtyTransformEnd = Mathf.Max(m_DirtyTransformEnd, end);
            }
        }

        // The record carries the section's geometry ranges: its geometry is acquired before and released with the instance.
        private int AddAccelInstance(Mesh mesh, int subMesh, in Matrix4x4 matrix, uint mask, in RayTracingInstanceRecord record, out int slot)
        {
            slot = AllocateInstanceSlot(record, matrix);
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

        private void UpdateAccelRecord(int handle, int slot, uint mask, in RayTracingInstanceRecord record)
        {
            m_InstanceRecords[slot] = record;
            m_InstanceRecordsDirty = true;
            if (m_Accel != null)
            {
                m_Accel.UpdateInstanceMask(handle, mask);
            }
        }

        private void UpdateAccelTransform(int handle, int slot, in Matrix4x4 matrix)
        {
            m_InstanceTransforms[slot] = RayTracingInstanceTransform.FromMatrix(matrix);
            MarkTransformsDirty(slot, slot + 1);
            if (m_Accel != null)
            {
                m_Accel.UpdateInstanceTransform(handle, matrix);
            }
        }

        private void RemoveAccelInstance(int handle, int slot, int geometry)
        {
            m_RetiredInstanceSlots.Add(slot);
            m_GeometryTable.Release(geometry);
            if (m_Accel != null)
            {
                m_Accel.RemoveInstance(handle);
            }
        }

        // The instance table's GPU buffer, grown to hold every slot; the frame-scope scene pass uploads the table into it
        // when it changed and binds it for the kernels that read hits.
        internal BufferHandle PrepareInstanceRecordBuffer()
        {
            if (PrepareInstanceBuffer(ref m_InstanceRecordBufferHandle, m_InstanceRecords.Length, Marshal.SizeOf<RayTracingInstanceRecord>(), "RayTracingInstances"))
            {
                m_InstanceRecordsDirty = true;
            }
            return m_InstanceRecordBufferHandle;
        }

        // The instance transforms' GPU buffer by the same slots; the scene pass uploads the changed range into it.
        internal BufferHandle PrepareInstanceTransformBuffer()
        {
            if (PrepareInstanceBuffer(ref m_InstanceTransformBufferHandle, m_InstanceTransforms.Length, Marshal.SizeOf<RayTracingInstanceTransform>(), "RayTracingInstanceTransforms"))
            {
                MarkTransformsDirty(0, m_InstanceTransforms.Length);
            }
            return m_InstanceTransformBufferHandle;
        }

        // True when the buffer was replaced: it holds nothing yet.
        private bool PrepareInstanceBuffer(ref BufferHandle bufferHandle, int slotCount, int stride, string name)
        {
            if (m_ResourcePool == null)
            {
                throw new InvalidOperationException("The ray tracing instance table needs the render context's resource pool.");
            }
            int required = Mathf.Max(1, slotCount);
            if (bufferHandle.buffer != null && bufferHandle.buffer.count >= required)
            {
                return false;
            }
            if (bufferHandle.buffer != null)
            {
                m_RetiredInstanceBufferHandles.Add(bufferHandle);
            }
            var descriptor = new BufferDescriptor(Mathf.NextPowerOfTwo(Mathf.Max(256, required)), stride, GraphicsBuffer.Target.Structured) { name = name };
            bufferHandle = m_ResourcePool.GetBuffer(descriptor);
            return true;
        }

        // The queue observer of the instance upload (the table and the changed transforms): a queued upload cleans what it
        // carried, a frame that is not accepted makes it dirty again, so the next frame uploads it again. A failed queue
        // cleaned nothing.
        internal IRGPassQueueObserver instanceUploadObserver => m_InstanceUploadObserver;

        private sealed class InstanceUploadObserver : IRGPassQueueObserver
        {
            private readonly InfinityRayTracingEnvironment m_Owner;

            internal InstanceUploadObserver(InfinityRayTracingEnvironment owner)
            {
                m_Owner = owner;
            }

            public void OnQueued() => m_Owner.OnInstanceUploadQueued();

            public void OnQueueFailed() { }
        }

        private void OnInstanceUploadQueued()
        {
            m_QueuedRecords = m_InstanceRecordsDirty;
            m_QueuedTransformFirst = m_DirtyTransformFirst;
            m_QueuedTransformEnd = m_DirtyTransformEnd;
            m_InstanceRecordsDirty = false;
            m_DirtyTransformFirst = int.MaxValue;
            m_DirtyTransformEnd = 0;
            m_InstanceUploadQueued = true;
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
                m_InstanceRecordsDirty |= m_QueuedRecords;
                MarkTransformsDirty(m_QueuedTransformFirst, m_QueuedTransformEnd);
            }
            m_InstanceUploadQueued = false;
            m_QueuedRecords = false;
            m_QueuedTransformFirst = int.MaxValue;
            m_QueuedTransformEnd = 0;
            if (m_BuildQueued)
            {
                m_NeedsBuild = !accepted;
            }
            m_BuildQueued = false;
            m_GeometryTable.CompleteFrame(accepted);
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

        // Its own scratch: the transport and the visibility trace record in the same frame-scope graph.
        public GraphicsBuffer PrepareGlobalIlluminationTransportScratch(uint width, uint height)
        {
            ulong bytes = m_GlobalIlluminationTransportShader.GetTraceScratchBufferRequiredSizeInBytes(width, height, 1);
            return AcquireScratchBuffer(ref m_GlobalIlluminationTransportScratchHandle, ref m_FallbackGlobalIlluminationTransportScratch, "URTGlobalIlluminationTransportScratch", bytes);
        }

        private GraphicsBuffer AcquireScratchBuffer(ref BufferHandle bufferHandle, ref GraphicsBuffer fallbackBuffer, string bufferName, ulong bytes)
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
            m_GeometryTable.FlushRetired(reuseFence);
            if (m_ResourcePool == null)
            {
                return;
            }
            for (int i = 0; i < m_RetiredScratchBufferHandles.Count; ++i)
            {
                m_ResourcePool.ReleaseBuffer(m_RetiredScratchBufferHandles[i], reuseFence);
            }
            m_RetiredScratchBufferHandles.Clear();
            for (int i = 0; i < m_RetiredInstanceBufferHandles.Count; ++i)
            {
                m_ResourcePool.ReleaseBuffer(m_RetiredInstanceBufferHandles[i], reuseFence);
            }
            m_RetiredInstanceBufferHandles.Clear();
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
#if UNITY_EDITOR
#endif
            DisposeContextOnly();
            m_GeometryTable.Dispose();
            m_MaterialConstants.Clear();
            if (m_InstanceRecords.IsCreated)
            {
                m_InstanceRecords.Dispose();
            }
            if (m_InstanceTransforms.IsCreated)
            {
                m_InstanceTransforms.Dispose();
            }
            if (m_ResourcePool != null && m_InstanceRecordBufferHandle.buffer != null)
            {
                m_ResourcePool.ReleaseBuffer(m_InstanceRecordBufferHandle, default);
                m_InstanceRecordBufferHandle = default;
            }
            if (m_ResourcePool != null && m_InstanceTransformBufferHandle.buffer != null)
            {
                m_ResourcePool.ReleaseBuffer(m_InstanceTransformBufferHandle, default);
                m_InstanceTransformBufferHandle = default;
            }

            BackendKind = ERayTracingBackend.Unavailable;
            BlockReason = "URT environment was disposed.";
        }

        private void DisposeContextOnly()
        {
            m_Shader = null;
            m_GlobalIlluminationVisibilityShader = null;
            m_GlobalIlluminationTransportShader = null;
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
                if (m_GlobalIlluminationTransportScratchHandle.buffer != null)
                {
                    m_ResourcePool.ReleaseBuffer(m_GlobalIlluminationTransportScratchHandle, default);
                    m_GlobalIlluminationTransportScratchHandle = default;
                }
                FlushRetired(default);
            }
            m_FallbackBuildScratch?.Release();
            m_FallbackBuildScratch = null;
            m_FallbackTraceScratch?.Release();
            m_FallbackTraceScratch = null;
            m_FallbackGlobalIlluminationTraceScratch?.Release();
            m_FallbackGlobalIlluminationTraceScratch = null;
            m_FallbackGlobalIlluminationTransportScratch?.Release();
            m_FallbackGlobalIlluminationTransportScratch = null;
        }
    }
}
