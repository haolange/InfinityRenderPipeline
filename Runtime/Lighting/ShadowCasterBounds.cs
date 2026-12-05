using System;
using System.Collections.Generic;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;
using InfinityTech.Core;
using InfinityTech.Core.Geometry;
using InfinityTech.Rendering.MeshPipeline;

namespace InfinityTech.Rendering.LightPipeline
{
    struct ShadowCasterQueryOutput
    {
        public int found;
        public float3 bmin;
        public float3 bmax;
    }

    /// <summary>Exact shadow-pass members on the cell grid. A directional query unions bounds; a local query stops at the first hit.</summary>
    [BurstCompile]
    struct ShadowCasterQueryJob : IJob
    {
        public byte stopAtFirst;
        public MeshCullingContext context;
        public EMeshEntityFlags requireFlags;
        [ReadOnly] public NativeArray<PassElementSetInfo> setInfo;
        [ReadOnly] public NativeArray<MeshGridCell> staticCells;
        [ReadOnly] public NativeArray<int> staticEntities;
        [ReadOnly] public NativeArray<MeshGridCell> dynamicCells;
        [ReadOnly] public NativeArray<int> dynamicEntities;
        [ReadOnly] public NativeArray<MeshEntity> entities;
        [ReadOnly] public NativeArray<BoundingBox> bounds;
        public NativeArray<ShadowCasterQueryOutput> result;

        public void Execute()
        {
            float3 bmin = new float3(float.MaxValue);
            float3 bmax = new float3(-float.MaxValue);
            int found = Walk(staticCells, staticEntities, ref bmin, ref bmax);
            if (found == 0 || stopAtFirst == 0)
            {
                found |= Walk(dynamicCells, dynamicEntities, ref bmin, ref bmax);
            }
            result[0] = new ShadowCasterQueryOutput { found = found, bmin = bmin, bmax = bmax };
        }

        int Walk(NativeArray<MeshGridCell> cells, NativeArray<int> cellEntities, ref float3 bmin, ref float3 bmax)
        {
            int found = 0;
            for (int c = 0; c < cells.Length; ++c)
            {
                MeshGridCell cell = cells[c];
                if ((cell.unionLayerMask & context.layerMask) == 0u
                    || (cell.unionSceneMask & context.sceneCullingMask) == 0ul
                    || (cell.unionRenderingLayerMask & context.renderingLayerMask) == 0u
                    || MeshCulling.ClassifyPlanes(context, cell.bounds) < 0)
                {
                    continue;
                }
                int end = cell.entityStart + cell.entityCount;
                for (int i = cell.entityStart; i < end; ++i)
                {
                    int entityIndex = cellEntities[i];
                    MeshEntity entity = entities[entityIndex];
                    if (!MeshPassMembership.IsMember(entity, requireFlags, setInfo) || !MeshCulling.Eligible(entity.desc, context))
                    {
                        continue;
                    }
                    BoundingBox bound = bounds[entityIndex];
                    if (MeshCulling.OutsidePlanes(context, bound))
                    {
                        continue;
                    }
                    float3 cmin = bound.center - bound.extents;
                    float3 cmax = bound.center + bound.extents;
                    bmin = math.min(bmin, cmin);
                    bmax = math.max(bmax, cmax);
                    found = 1;
                    if (stopAtFirst != 0)
                    {
                        return found;
                    }
                }
            }
            return found;
        }
    }

    // Shadow casters are the entities with members in the shadow caster pass the pipeline names.
    // A slot is addressed by light id and scene mask. Its generation is the static grid revision, the dynamic grid
    // revision and the shadow pass revision. A slot that was not queried for more than one frame is dropped.
    internal sealed class ShadowCasterBounds
    {
        static readonly MeshLODProjection s_QueryLod = new MeshLODProjection { origin = float3.zero, scale = 1f, bias = 1f };

        MeshWorld m_World;
        MeshPassId m_ShadowPass;
        BoundsSlot[] m_Bounds = Array.Empty<BoundsSlot>();
        int m_BoundsCount;
        LocalSlot[] m_Local = Array.Empty<LocalSlot>();
        int m_LocalCount;
        readonly Dictionary<(ulong, ulong), int> m_BoundsMap = new Dictionary<(ulong, ulong), int>();
        readonly Dictionary<(ulong, ulong), int> m_LocalMap = new Dictionary<(ulong, ulong), int>();
        int m_Frame = int.MinValue;
        readonly Plane[] m_LocalPlanes = new Plane[6];

        internal int BoundsSlotCount => m_BoundsCount;
        internal int LocalSlotCount => m_LocalCount;

        internal static bool ExcludesStatic(Light light, ShadowmaskMode shadowmaskMode)
        {
            LightBakingOutput baking = light.bakingOutput;
            return baking.isBaked && baking.lightmapBakeType == LightmapBakeType.Mixed
                && baking.mixedLightingMode == MixedLightingMode.Shadowmask
                && shadowmaskMode == ShadowmaskMode.Shadowmask;
        }

        // shadowPass is the pipeline's shadow caster pass in the world's pass table.
        // The grid build is completed once here, before any light query.
        internal void Collect(MeshWorld world, MeshPassId shadowPass, int frame)
        {
            if (frame != m_Frame)
            {
                m_Frame = frame;
                CompactBounds(frame);
                CompactLocal(frame);
            }
            if (m_World != world || m_ShadowPass.index != shadowPass.index)
            {
                m_BoundsCount = 0;
                m_LocalCount = 0;
                m_BoundsMap.Clear();
                m_LocalMap.Clear();
            }
            m_World = world;
            m_ShadowPass = shadowPass;
            world.grid.ScheduleBuild(world).Complete();
        }

        internal bool TryGetBounds(Light light, Camera camera, out Bounds bounds)
        {
            bounds = default;
            ulong sceneMask = CameraSceneCulling.Mask(camera);
            uint renderingMask = RenderingLayerUtility.Validate(unchecked((uint)light.renderingLayerMask));
            ulong lightId = UnityEntityId.ToUInt64(light);
            int staticGrid = m_World.staticGridRevision;
            int dynamicGrid = m_World.dynamicGridRevision;
            uint passRevision = m_World.GetPassCache(m_ShadowPass).revision;
            int slot = m_BoundsMap.TryGetValue((lightId, sceneMask), out int boundsSlot) ? boundsSlot : -1;
            if (slot >= 0 && SameBounds(m_Bounds[slot], staticGrid, dynamicGrid, passRevision, light, renderingMask))
            {
                m_Bounds[slot].frame = m_Frame;
                bounds = m_Bounds[slot].bounds;
                return m_Bounds[slot].found;
            }
            bool found = QueryBounds(light.cullingMask, sceneMask, renderingMask, out bounds);
            var stored = new BoundsSlot
            {
                lightId = lightId, sceneMask = sceneMask, staticGrid = staticGrid, dynamicGrid = dynamicGrid, passRevision = passRevision,
                cullingMask = light.cullingMask, renderingMask = renderingMask, found = found, bounds = bounds, frame = m_Frame
            };
            if (slot >= 0)
            {
                m_Bounds[slot] = stored;
            }
            else
            {
                Add(ref m_Bounds, ref m_BoundsCount, stored);
                m_BoundsMap.Add((lightId, sceneMask), m_BoundsCount - 1);
            }
            return found;
        }

        internal bool HasLocalCaster(in LightRecord record, Light light, Camera camera, int tileResolution, float guardTexels)
        {
            ulong sceneMask = CameraSceneCulling.Mask(camera);
            uint renderingMask = RenderingLayerUtility.Validate(unchecked((uint)light.renderingLayerMask));
            ulong lightId = UnityEntityId.ToUInt64(light);
            int staticGrid = m_World.staticGridRevision;
            int dynamicGrid = m_World.dynamicGridRevision;
            uint passRevision = m_World.GetPassCache(m_ShadowPass).revision;
            int slot = m_LocalMap.TryGetValue((lightId, sceneMask), out int localSlot) ? localSlot : -1;
            if (slot >= 0 && SameLocal(m_Local[slot], record, light, renderingMask, tileResolution, guardTexels, staticGrid, dynamicGrid, passRevision))
            {
                m_Local[slot].frame = m_Frame;
                return m_Local[slot].found;
            }
            bool found;
            using (LightCpuMarkers.s_CasterQuery.Auto())
            {
                found = false;
                int faces = LightRecordPack.LocalShadowSliceCount(record);
                for (int face = 0; face < faces && !found; ++face)
                {
                    ShadowAllocator.LocalShadowViewProjection frustum = ShadowAllocator.LocalShadowFrustum(record, light, face, tileResolution, guardTexels);
                    if (!frustum.valid)
                    {
                        continue;
                    }
                    GeometryUtility.CalculateFrustumPlanes(frustum.projection * frustum.view, m_LocalPlanes);
                    MeshCullingContext context = MeshCullingContext.Create(m_LocalPlanes, light.cullingMask, sceneMask, renderingMask, true, s_QueryLod);
                    found = RunQuery(context, true).found != 0;
                }
            }
            var stored = new LocalSlot
            {
                lightId = lightId, sceneMask = sceneMask, staticGrid = staticGrid, dynamicGrid = dynamicGrid, passRevision = passRevision,
                cullingMask = light.cullingMask, renderingMask = renderingMask, tileResolution = tileResolution, guardTexels = guardTexels,
                position = record.positionRange, forward = record.forward, right = record.right, shape = record.shape, area = record.area, flags = record.flags,
                shadowNear = light.shadowNearPlane, spotAngle = light.spotAngle, found = found, frame = m_Frame
            };
            if (slot >= 0)
            {
                m_Local[slot] = stored;
            }
            else
            {
                Add(ref m_Local, ref m_LocalCount, stored);
                m_LocalMap.Add((lightId, sceneMask), m_LocalCount - 1);
            }
            return found;
        }

        bool QueryBounds(int cullingMask, ulong sceneMask, uint renderingMask, out Bounds bounds)
        {
            using (LightCpuMarkers.s_CasterQuery.Auto())
            {
                MeshCullingContext context = MeshCullingContext.Create(ReadOnlySpan<Plane>.Empty, cullingMask, sceneMask, renderingMask, true, s_QueryLod);
                ShadowCasterQueryOutput output = RunQuery(context, false);
                if (output.found == 0)
                {
                    bounds = default;
                    return false;
                }
                float3 center = (output.bmin + output.bmax) * 0.5f;
                float3 size = output.bmax - output.bmin;
                bounds = new Bounds((Vector3)center, (Vector3)size);
                return true;
            }
        }

        ShadowCasterQueryOutput RunQuery(in MeshCullingContext context, bool stopAtFirst)
        {
            MeshEntityGrid grid = m_World.grid;
            MeshPassCache cache = m_World.GetPassCache(m_ShadowPass);
            var output = new NativeArray<ShadowCasterQueryOutput>(1, Allocator.TempJob);
            try
            {
                new ShadowCasterQueryJob
                {
                    stopAtFirst = (byte)(stopAtFirst ? 1 : 0),
                    context = context,
                    requireFlags = cache.desc.requireEntityFlags,
                    setInfo = cache.setInfo,
                    staticCells = grid.staticCells,
                    staticEntities = grid.staticEntities,
                    dynamicCells = grid.dynamicCells,
                    dynamicEntities = grid.dynamicEntities,
                    entities = m_World.entities,
                    bounds = m_World.entityBounds,
                    result = output
                }.Schedule().Complete();
                return output[0];
            }
            finally
            {
                output.Dispose();
            }
        }

        struct BoundsSlot
        {
            internal ulong lightId, sceneMask;
            internal int staticGrid, dynamicGrid, cullingMask;
            internal uint passRevision, renderingMask;
            internal bool found;
            internal Bounds bounds;
            internal int frame;
        }

        struct LocalSlot
        {
            internal ulong lightId, sceneMask;
            internal int staticGrid, dynamicGrid, cullingMask, flags, tileResolution;
            internal uint passRevision, renderingMask;
            internal float guardTexels, shadowNear, spotAngle;
            internal Vector4 position, forward, right, shape, area;
            internal bool found;
            internal int frame;
        }

        static bool SameBounds(in BoundsSlot slot, int staticGrid, int dynamicGrid, uint passRevision, Light light, uint renderingMask)
            => slot.staticGrid == staticGrid && slot.dynamicGrid == dynamicGrid && slot.passRevision == passRevision
                && slot.cullingMask == light.cullingMask && slot.renderingMask == renderingMask;

        static bool SameLocal(in LocalSlot slot, in LightRecord record, Light light, uint renderingMask, int tileResolution, float guardTexels,
            int staticGrid, int dynamicGrid, uint passRevision)
            => slot.staticGrid == staticGrid && slot.dynamicGrid == dynamicGrid && slot.passRevision == passRevision
                && slot.cullingMask == light.cullingMask && slot.renderingMask == renderingMask
                && slot.tileResolution == tileResolution && slot.guardTexels == guardTexels
                && slot.flags == record.flags && slot.shadowNear == light.shadowNearPlane && slot.spotAngle == light.spotAngle
                && slot.position == record.positionRange && slot.forward == record.forward && slot.right == record.right
                && slot.shape == record.shape && slot.area == record.area;

        void CompactBounds(int frame)
        {
            int write = 0;
            for (int i = 0; i < m_BoundsCount; ++i)
            {
                if (frame - m_Bounds[i].frame <= 1)
                {
                    m_Bounds[write++] = m_Bounds[i];
                }
            }
            m_BoundsCount = write;
            m_BoundsMap.Clear();
            for (int i = 0; i < write; ++i)
            {
                m_BoundsMap.Add((m_Bounds[i].lightId, m_Bounds[i].sceneMask), i);
            }
        }

        void CompactLocal(int frame)
        {
            int write = 0;
            for (int i = 0; i < m_LocalCount; ++i)
            {
                if (frame - m_Local[i].frame <= 1)
                {
                    m_Local[write++] = m_Local[i];
                }
            }
            m_LocalCount = write;
            m_LocalMap.Clear();
            for (int i = 0; i < write; ++i)
            {
                m_LocalMap.Add((m_Local[i].lightId, m_Local[i].sceneMask), i);
            }
        }

        static void Add<T>(ref T[] slots, ref int count, T value)
        {
            if (count == slots.Length)
            {
                Array.Resize(ref slots, math.max(4, slots.Length * 2));
            }
            slots[count++] = value;
        }
    }
}
