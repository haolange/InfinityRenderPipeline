using System;
using UnityEngine;
using Unity.Mathematics;
using InfinityTech.Core;
using InfinityTech.Core.Geometry;
using InfinityTech.Rendering;
using InfinityTech.Rendering.MeshPipeline;
using InfinityTech.Rendering.MaterialPipeline;

namespace InfinityTech.Component
{
    /// <summary>
    /// Content-side proxy of one mesh entity. The entity's LOD chain comes from its <see cref="MeshAsset"/>, and every
    /// submesh of every LOD level is one element carrying its level. Elements draw with the component's materials,
    /// indexed by the asset's material slots. Property edits mark the component dirty; once per frame the render context
    /// syncs every dirty component inside one <see cref="MeshWorldUpdate"/>. A component whose asset or materials cannot
    /// be drawn is reported with its context and not drawn; it does not roll back the other components.
    /// </summary>
    [ExecuteAlways]
#if UNITY_EDITOR
    [UnityEditor.CanEditMultipleObjects]
#endif
    [AddComponentMenu("InfinityRenderer/Mesh Component")]
    public partial class MeshComponent : EntityComponent
    {
        private struct MaterialSnapshot
        {
            public ulong id;
            public MeshMaterialState state;
        }

        [Header("State")]
        [SerializeField] private EMeshMobility mobility = EMeshMobility.Static;

        [Header("Mesh")]
        [SerializeField] private MeshAsset asset;

        [Header("Material")]
        [SerializeField] private Material[] materials;

        [Header("Lighting")]
        [SerializeField] private ECastShadowMethod castShadow = ECastShadowMethod.Off;
        [SerializeField] private bool receiveShadow = true;
        [SerializeField] private bool affectIndirectLighting = true;

        [Header("Rendering")]
        [SerializeField] private bool visible = true;
        [SerializeField] private ERenderingLayer renderingLayer = ERenderingLayer.LightLayerDefault;
        [SerializeField] private int renderPriority = 0;
        [SerializeField] private EMotionType motionVector = EMotionType.Object;

        /// <summary>What this component published to one world. Arrays are replaced, never edited in place.</summary>
        private struct SyncState
        {
            public int worldId;
            public MeshEntityId entity;
            public MaterialSnapshot[] materials;
            public MeshAsset asset;
            /// <summary>Submesh count per LOD level, shared with the geometry state that never edits it in place.</summary>
            public int[] subMeshCounts;
            public uint geometryRevision;
            // The mesh bounds and, as world margin, the largest vertex displacement (meters) of the drawn materials.
            public MeshEntityBounds bounds;
            public EMeshMobility mobility;
            public MeshEntityDesc desc;
            public int priority;
        }

        // Main-thread reusable descriptor buffer during Commit transactions (AGENTS R17).
        private static MeshElementDesc[] s_ElementScratch = new MeshElementDesc[64];

        // m_State matches the committed world; m_Next is staged while the frame transaction is open.
        private SyncState m_State;
        private SyncState m_Next;
        private bool m_Staged;
        private BoundingBox m_BoundBox;
        private bool m_DirtyEnqueued;
        private uint m_RegistrationEpoch;
        private ulong m_RegistryId;

        internal MeshEntityId entityId => m_State.entity;

        private ulong SceneCullingMask
        {
            get
            {
#if UNITY_EDITOR
                return gameObject.sceneCullingMask;
#else
                return ulong.MaxValue;
#endif
            }
        }

        protected override void OnRegister()
        {
            uint epoch = ++m_RegistrationEpoch;
            if (!s_RoutingSubscribed)
            {
                MaterialRouteUtility.routingChanged += InvalidateMaterialRouting;
                s_RoutingSubscribed = true;
            }
            m_RegistryId = UnityEntityId.ToUInt64(this);
            s_Registry.Register(m_RegistryId, this);
            RefreshGeometryReference();
            s_PendingRegistrations.Add((this, epoch));
        }

        protected override void UnRegister()
        {
            ++m_RegistrationEpoch;
            s_Registry.Unregister(m_RegistryId);
            ReleaseGeometryReference();
            SyncState published = m_State;
            // Clear local state immediately so UnRegister is idempotent across OnDisable and OnDestroy.
            ResetSyncState();
            m_DirtyEnqueued = false;
            transformPending = false;
            s_PendingRemovals.Add((published.entity, published.worldId));
        }

        public void MarkDirty()
        {
            if (m_DirtyEnqueued)
            {
                return;
            }
            m_DirtyEnqueued = true;
            s_PendingSyncs.Add(this);
        }

        private void ResetSyncState()
        {
            m_State = default;
            m_Next = default;
            m_Staged = false;
        }

        private bool IsPublishedIn(MeshWorld world, in SyncState state) => state.worldId == world.worldId && world.IsAlive(state.entity);

        /// <summary>
        /// Stages this component's current state in the frame's transaction. The render context publishes the staged
        /// state after the transaction commits and abandons it when the transaction rolls back.
        /// </summary>
        internal void Sync(MeshWorld world, in MeshWorldUpdate update)
        {
            m_DirtyEnqueued = false;
            RefreshGeometryReference();
            SyncState current = m_Staged ? m_Next : m_State;
            bool alive = IsPublishedIn(world, current);
            bool drawable = isActiveAndEnabled && asset != null && materials != null && m_Geometry != null;
            if (drawable && !TryValidate(world, out string error))
            {
                Debug.LogError($"MeshComponent '{name}' is not drawn: {error}", this);
                drawable = false;
            }
            if (!drawable)
            {
                if (alive)
                {
                    update.RemoveEntity(current.entity);
                }
                Stage(default);
                return;
            }

            GeometryState geometry = m_Geometry;
            var bounds = new MeshEntityBounds(geometry.bounds, VertexDisplacement(geometry));
            MeshEntityDesc desc = BuildDesc(bounds.worldMargin > 0.0f);
            if (!alive || !ReferenceEquals(current.asset, asset) || !SameCounts(current.subMeshCounts, geometry.subMeshCounts) || current.geometryRevision != geometry.revision)
            {
                if (alive)
                {
                    update.RemoveEntity(current.entity);
                }
                Stage(Create(world, update, desc, bounds));
                return;
            }

            SyncState next = current;
            if (!desc.Equals(current.desc))
            {
                update.SetEntityDesc(current.entity, desc);
                next.desc = desc;
            }
            // A changed displacement keeps the entity: a dynamic entity's bounds change with its mobility record, a static
            // entity's world box with its next pose, written after this transaction. An entity that turns static takes its
            // pose the same way: the stored one is the last dynamic update's, a frame old.
            bool boundsChanged = !bounds.Equals(current.bounds);
            bool mobilityChanged = mobility != current.mobility;
            if (mobilityChanged || (boundsChanged && mobility == EMeshMobility.Dynamic))
            {
                update.SetEntityMobility(current.entity, mobility == EMeshMobility.Dynamic ? transform : null, bounds);
                next.mobility = mobility;
            }
            if ((mobilityChanged || boundsChanged) && mobility == EMeshMobility.Static)
            {
                MarkTransformDirty();
            }
            next.bounds = bounds;
            bool idChanged = false;
            bool stateChanged = false;
            for (int i = 0; i < current.materials.Length; ++i)
            {
                MaterialSnapshot material = ReadMaterial(geometry.elementSlot[i]);
                bool idDiffers = material.id != current.materials[i].id;
                bool stateDiffers = !material.state.Equals(current.materials[i].state);
                if (!idDiffers && !stateDiffers)
                {
                    continue;
                }
                if (ReferenceEquals(next.materials, current.materials))
                {
                    next.materials = (MaterialSnapshot[])current.materials.Clone();
                }
                next.materials[i] = material;
                idChanged |= idDiffers;
                stateChanged |= stateDiffers;
            }
            if (idChanged)
            {
                SetEntityElementSet(update, current.entity, geometry, next.materials);
            }
            else if (stateChanged)
            {
                for (int i = 0; i < current.materials.Length; ++i)
                {
                    MaterialSnapshot material = next.materials[i];
                    if (material.id != 0 && !material.state.Equals(current.materials[i].state))
                    {
                        update.SetMaterialState(material.id, material.state);
                    }
                }
            }
            if (renderPriority != current.priority)
            {
                update.SetEntityPriority(current.entity, renderPriority);
                next.priority = renderPriority;
            }
            Stage(next);
        }

        private void Stage(in SyncState next)
        {
            m_Next = next;
            m_Staged = true;
        }

        internal void PublishSync()
        {
            if (!m_Staged)
            {
                return;
            }
            m_State = m_Next;
            m_Next = default;
            m_Staged = false;
        }

        internal void AbandonSync()
        {
            m_Next = default;
            m_Staged = false;
        }

        private SyncState Create(MeshWorld world, in MeshWorldUpdate update, in MeshEntityDesc desc, in MeshEntityBounds bounds)
        {
            GeometryState geometry = m_Geometry;
            float4x4 localToWorld = transform.localToWorldMatrix;
            m_BoundBox = bounds.ToWorld(localToWorld);
            int elementCount = geometry.elementLod.Length;
            var state = new SyncState
            {
                worldId = world.worldId,
                entity = update.CreateEntity(localToWorld, m_BoundBox, desc, renderPriority),
                materials = new MaterialSnapshot[elementCount],
                asset = asset,
                subMeshCounts = geometry.subMeshCounts,
                geometryRevision = geometry.revision,
                bounds = bounds,
                mobility = mobility,
                desc = desc,
                priority = renderPriority
            };
            for (int i = 0; i < elementCount; ++i)
            {
                state.materials[i] = ReadMaterial(geometry.elementSlot[i]);
            }
            SetEntityElementSet(update, state.entity, geometry, state.materials);
            if (mobility == EMeshMobility.Dynamic)
            {
                update.SetEntityMobility(state.entity, transform, state.bounds);
            }
            return state;
        }

        private void SetEntityElementSet(in MeshWorldUpdate update, MeshEntityId entity, GeometryState geometry, MaterialSnapshot[] snapshots)
        {
            int elementCount = geometry.elementLod.Length;
            if (s_ElementScratch.Length < elementCount)
            {
                Array.Resize(ref s_ElementScratch, elementCount);
            }
            for (int i = 0; i < elementCount; ++i)
            {
                int lod = geometry.elementLod[i];
                MaterialSnapshot material = snapshots[i];
                s_ElementScratch[i] = new MeshElementDesc
                {
                    meshId = geometry.meshIds[lod],
                    submesh = geometry.elementSubmesh[i],
                    level = (byte)lod,
                    materialId = material.id,
                    materialState = material.state
                };
            }
            update.SetEntityElementSet(entity, asset.BuildLodChain(), new ReadOnlySpan<MeshElementDesc>(s_ElementScratch, 0, elementCount));
        }

        private static bool SameCounts(int[] a, int[] b)
        {
            if (ReferenceEquals(a, b))
            {
                return true;
            }
            if (a == null || b == null || a.Length != b.Length)
            {
                return false;
            }
            for (int i = 0; i < a.Length; ++i)
                if (a[i] != b[i])
                {
                    return false;
                }
            return true;
        }

        /// <summary>The component's material at <paramref name="slot"/>; a missing slot or a null material is no material.</summary>
        private MaterialSnapshot ReadMaterial(int slot)
        {
            Material material = slot >= 0 && slot < materials.Length ? materials[slot] : null;
            if (material == null)
            {
                return default;
            }
            MaterialRouteUtility.ReadMeshRoute(material, out int route, out int stage, out int queue, out Shader shader);
            byte emissive = MaterialRouteUtility.EmissionEnables(material) ? (byte)1 : (byte)0;
            return new MaterialSnapshot { id = UnityEntityId.ToUInt64(material), state = new MeshMaterialState(queue, route, stage, UnityEntityId.ToUInt64(shader), emissive) };
        }

        /// <summary>
        /// The asset must be valid and its live meshes must match the cached geometry, and every material that a drawn
        /// slot selects must route through Infinity surface routing, read entity data through the mesh instancing interface
        /// and declare each pass its route enables.
        /// </summary>
        private bool TryValidate(MeshWorld world, out string error)
        {
            error = null;
            try
            {
                asset.ThrowIfInvalid();
            }
            catch (System.InvalidOperationException exception)
            {
                error = exception.Message;
                return false;
            }
            GeometryState geometry = m_Geometry;
            System.ReadOnlySpan<Mesh> meshes = asset.Meshes;
            if (meshes.Length != geometry.meshes.Length)
            {
                error = $"MeshAsset '{asset.name}' changed its LOD levels without a notification; call MeshComponent.NotifyGeometryChanged.";
                return false;
            }
            for (int i = 0; i < meshes.Length; ++i)
            {
                if (!ReferenceEquals(meshes[i], geometry.meshes[i]) || meshes[i].subMeshCount != geometry.subMeshCounts[i])
                {
                    error = $"mesh '{meshes[i].name}' (LOD {i} of MeshAsset '{asset.name}') changed in place; call MeshComponent.NotifyGeometryChanged.";
                    return false;
                }
            }
            foreach (int slot in geometry.drawnSlots)
            {
                Material material = slot < materials.Length ? materials[slot] : null;
                if (material == null)
                {
                    continue;
                }
                if (!MeshPassShaderUtility.SupportsMeshInstancing(material.shader))
                {
                    error = $"shader '{material.shader.name}' of material '{material.name}' does not declare InfinityMeshInstancing.";
                    return false;
                }
                int route, stage;
                try
                {
                    MaterialRouteUtility.ReadMeshRoute(material, out route, out stage, out _, out Shader _);
                }
                catch (System.InvalidOperationException exception)
                {
                    error = exception.Message;
                    return false;
                }
                foreach (MeshPassDesc pass in world.passes)
                {
                    if (!MaterialRouteUtility.RouteEnablesPass(route, stage, pass.lightMode, MaterialRouteUtility.EmissionEnables(material)))
                    {
                        continue;
                    }
                    if (MeshPassShaderUtility.FindPassIndex(material, pass.lightMode) < 0)
                    {
                        error = $"material '{material.name}' routes to '{pass.lightMode}', which shader '{material.shader.name}' does not declare.";
                        return false;
                    }
                }
            }
            return true;
        }

        // The largest vertex displacement among the materials the asset draws with (MaterialRouteUtility), 0 without one.
        private float VertexDisplacement(GeometryState geometry)
        {
            float displacement = 0.0f;
            foreach (int slot in geometry.drawnSlots)
            {
                Material material = slot < materials.Length ? materials[slot] : null;
                if (material != null)
                {
                    displacement = Mathf.Max(displacement, MaterialRouteUtility.ReadMeshDisplacement(material));
                }
            }
            return displacement;
        }

        // A material that displaces vertices puts the entity in the motion pass whatever its motion setting: its vertices
        // move without a transform change.
        private MeshEntityDesc BuildDesc(bool vertexDisplacement)
        {
            EMeshEntityFlags flags = EMeshEntityFlags.None;
            if (visible)
            {
                flags |= EMeshEntityFlags.Visible;
            }
            if (receiveShadow)
            {
                flags |= EMeshEntityFlags.ReceiveShadow;
            }
            if (castShadow != ECastShadowMethod.Off)
            {
                flags |= EMeshEntityFlags.CastShadow;
            }
            // Static and moving geometry take part in global illumination: a bake cooks the static, the runtime producers see
            // both (a moving occluder restales only the visibility runs whose light it can shadow).
            if (affectIndirectLighting)
            {
                flags |= EMeshEntityFlags.AffectIndirect;
            }
            if (motionVector == EMotionType.Object || vertexDisplacement)
            {
                flags |= EMeshEntityFlags.ObjectMotion;
            }
            return new MeshEntityDesc
            {
                layerMask = 1 << gameObject.layer,
                sceneCullingMask = SceneCullingMask,
                renderingLayerMask = (uint)renderingLayer,
                flags = flags,
                ownerId = UnityEntityId.ToUInt64(this)
            };
        }

#if UNITY_EDITOR
        private void OnDrawGizmosSelected()
        {
            Geometry.DrawBound(m_BoundBox, Color.blue);
        }

        private void OnValidate()
        {
            if (!isActiveAndEnabled || !gameObject.scene.IsValid())
            {
                return;
            }
            // Inspector edits are an explicit resource notification.
            NotifyGeometryChanged();
        }
#endif
    }
}
