using System;
using System.Collections.Generic;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;
using InfinityTech.Component;
using InfinityTech.Core;
using InfinityTech.Core.Geometry;
using InfinityTech.Rendering.MeshPipeline;

namespace InfinityTech.Rendering.LightPipeline
{
    internal struct ShadowCasterQueryOutput
    {
        public int found;
        public float3 bmin;
        public float3 bmax;
    }

    /// <summary>
    /// Exact shadow-pass members on one half of the cell grid (static or dynamic). A directional query unions bounds; a
    /// local query stops at the first hit. A half without a member leaves the bounds at their empty extremes, which a
    /// min/max union with the other half ignores.
    /// </summary>
    [BurstCompile]
    internal struct ShadowCasterQueryJob : IJob
    {
        public byte stopAtFirst;
        public MeshCullingContext context;
        public EMeshEntityFlags requireFlags;
        [ReadOnly] public NativeArray<PassElementSetInfo> setInfo;
        [ReadOnly] public NativeArray<MeshGridCell> cells;
        [ReadOnly] public NativeArray<int> cellEntities;
        [ReadOnly] public NativeArray<MeshEntity> entities;
        [ReadOnly] public NativeArray<BoundingBox> bounds;
        public NativeArray<ShadowCasterQueryOutput> result;

        public void Execute()
        {
            float3 bmin = new float3(float.MaxValue);
            float3 bmax = new float3(-float.MaxValue);
            int found = Walk(ref bmin, ref bmax);
            result[0] = new ShadowCasterQueryOutput { found = found, bmin = bmin, bmax = bmax };
        }

        private int Walk(ref float3 bmin, ref float3 bmax)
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
    // A slot is addressed by light id and scene mask and holds one result per grid half. The static half is queried again
    // when the static grid revision changes, the dynamic half when the dynamic grid revision changes, and both when the
    // shadow pass revision or the light's own facts change. A slot that was not queried for more than one frame is dropped.
    internal sealed class ShadowCasterBounds
    {
        private static readonly MeshLODProjection s_QueryLod = new MeshLODProjection { origin = float3.zero, scale = 1f, bias = 1f };

        private MeshWorld m_World;
        private MeshPassId m_ShadowPass;
        private BoundsSlot[] m_Bounds = Array.Empty<BoundsSlot>();
        private int m_BoundsCount;
        private LocalSlot[] m_Local = Array.Empty<LocalSlot>();
        private int m_LocalCount;
        private readonly Dictionary<(ulong, ulong), int> m_BoundsMap = new Dictionary<(ulong, ulong), int>();
        private readonly Dictionary<(ulong, ulong), int> m_LocalMap = new Dictionary<(ulong, ulong), int>();
        private int m_Frame = int.MinValue;
        private readonly Plane[] m_LocalPlanes = new Plane[6];
        // One culling context per valid face of the local light being queried; both grid halves read the same contexts.
        private readonly MeshCullingContext[] m_LocalContexts = new MeshCullingContext[6];

        internal int BoundsSlotCount => m_BoundsCount;
        internal int LocalSlotCount => m_LocalCount;
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
        // Grid-half queries run since construction, for tests.
        internal int staticQueryCount
        {
            get;
            private set;
        }
        internal int dynamicQueryCount
        {
            get;
            private set;
        }
#endif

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

        internal bool TryGetBounds(InfinityAdditionalLightData lightData, Camera camera, out Bounds bounds)
        {
            ulong sceneMask = CameraSceneCulling.Mask(camera);
            uint renderingMask = RenderingLayerUtility.Validate((uint)lightData.shadowLayer);
            int cullingMask = lightData.attachedLight.cullingMask;
            ulong lightId = lightData.lightId;
            int staticGrid = m_World.staticGridRevision;
            int dynamicGrid = m_World.dynamicGridRevision;
            uint passRevision = m_World.GetPassCache(m_ShadowPass).revision;
            int slot = m_BoundsMap.TryGetValue((lightId, sceneMask), out int boundsSlot) ? boundsSlot : -1;
            bool sameLight = slot >= 0 && SameBoundsLight(m_Bounds[slot], passRevision, cullingMask, renderingMask);
            BoundsSlot stored = sameLight
                ? m_Bounds[slot]
                : new BoundsSlot
                {
                    lightId = lightId, sceneMask = sceneMask, passRevision = passRevision,
                    cullingMask = cullingMask, renderingMask = renderingMask
                };
            bool staticStale = !sameLight || stored.staticGrid != staticGrid;
            bool dynamicStale = !sameLight || stored.dynamicGrid != dynamicGrid;
            if (staticStale || dynamicStale)
            {
                using (LightCpuMarkers.s_CasterQuery.Auto())
                {
                    MeshCullingContext context = MeshCullingContext.Create(ReadOnlySpan<Plane>.Empty, cullingMask, sceneMask, renderingMask, true, s_QueryLod);
                    if (staticStale)
                    {
                        stored.staticHalf = RunQuery(context, false, false);
                        stored.staticGrid = staticGrid;
                    }
                    if (dynamicStale)
                    {
                        stored.dynamicHalf = RunQuery(context, false, true);
                        stored.dynamicGrid = dynamicGrid;
                    }
                }
            }
            stored.frame = m_Frame;
            if (slot >= 0)
            {
                m_Bounds[slot] = stored;
            }
            else
            {
                Add(ref m_Bounds, ref m_BoundsCount, stored);
                m_BoundsMap.Add((lightId, sceneMask), m_BoundsCount - 1);
            }
            return UnionHalves(stored.staticHalf, stored.dynamicHalf, out bounds);
        }

        // A half without a member holds the empty extremes, so the min/max union equals the bounds of the other half.
        private static bool UnionHalves(in ShadowCasterQueryOutput staticHalf, in ShadowCasterQueryOutput dynamicHalf, out Bounds bounds)
        {
            if (staticHalf.found == 0 && dynamicHalf.found == 0)
            {
                bounds = default;
                return false;
            }
            float3 bmin = math.min(staticHalf.bmin, dynamicHalf.bmin);
            float3 bmax = math.max(staticHalf.bmax, dynamicHalf.bmax);
            float3 center = (bmin + bmax) * 0.5f;
            float3 size = bmax - bmin;
            bounds = new Bounds((Vector3)center, (Vector3)size);
            return true;
        }

        internal bool HasLocalCaster(in LightRecord record, InfinityAdditionalLightData lightData, Camera camera, int tileResolution, float guardTexels)
        {
            ulong sceneMask = CameraSceneCulling.Mask(camera);
            uint renderingMask = RenderingLayerUtility.Validate((uint)lightData.shadowLayer);
            int cullingMask = lightData.attachedLight.cullingMask;
            ulong lightId = lightData.lightId;
            int staticGrid = m_World.staticGridRevision;
            int dynamicGrid = m_World.dynamicGridRevision;
            uint passRevision = m_World.GetPassCache(m_ShadowPass).revision;
            int slot = m_LocalMap.TryGetValue((lightId, sceneMask), out int localSlot) ? localSlot : -1;
            bool sameLight = slot >= 0 && SameLocalLight(m_Local[slot], record, lightData, cullingMask, renderingMask, tileResolution, guardTexels, passRevision);
            LocalSlot stored = sameLight
                ? m_Local[slot]
                : new LocalSlot
                {
                    lightId = lightId, sceneMask = sceneMask, passRevision = passRevision,
                    cullingMask = cullingMask, renderingMask = renderingMask, tileResolution = tileResolution, guardTexels = guardTexels,
                    position = record.positionRange, forward = record.forward, right = record.right, shape = record.shape, area = record.area, flags = record.flags,
                    shadowNear = lightData.shadowNearPlane, spotAngle = lightData.spotAngle
                };
            bool staticStale = !sameLight || stored.staticGrid != staticGrid;
            bool dynamicStale = !stored.dynamicKnown || stored.dynamicGrid != dynamicGrid;
            // A static caster already answers the query, so the dynamic half is asked only when the static half has none.
            // A skipped dynamic half keeps the revision it last ran at and is asked again once the static hit is gone.
            if (staticStale || (!stored.staticFound && dynamicStale))
            {
                using (LightCpuMarkers.s_CasterQuery.Auto())
                {
                    int contextCount = BuildLocalContexts(record, lightData, cullingMask, sceneMask, renderingMask, tileResolution, guardTexels);
                    if (staticStale)
                    {
                        stored.staticFound = QueryLocalHalf(contextCount, false);
                        stored.staticGrid = staticGrid;
                    }
                    if (!stored.staticFound && dynamicStale)
                    {
                        stored.dynamicFound = QueryLocalHalf(contextCount, true);
                        stored.dynamicGrid = dynamicGrid;
                        stored.dynamicKnown = true;
                    }
                }
            }
            // Without a static hit the dynamic half is current here: it was either fresh or just queried.
            bool found = stored.staticFound || stored.dynamicFound;
            stored.frame = m_Frame;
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

        // Writes the culling context of every valid face of the local light into m_LocalContexts and returns their count.
        private int BuildLocalContexts(in LightRecord record, InfinityAdditionalLightData lightData, int cullingMask, ulong sceneMask, uint renderingMask, int tileResolution, float guardTexels)
        {
            int contextCount = 0;
            int faces = LightRecordPack.LocalShadowSliceCount(record);
            for (int face = 0; face < faces; ++face)
            {
                ShadowAllocator.LocalShadowViewProjection frustum = ShadowAllocator.LocalShadowFrustum(record, lightData.shadowNearPlane, lightData.spotAngle, face, tileResolution, guardTexels);
                if (!frustum.valid)
                {
                    continue;
                }
                GeometryUtility.CalculateFrustumPlanes(frustum.projection * frustum.view, m_LocalPlanes);
                m_LocalContexts[contextCount++] = MeshCullingContext.Create(m_LocalPlanes, cullingMask, sceneMask, renderingMask, true, s_QueryLod);
            }
            return contextCount;
        }

        // Whether any face context sees a member of one grid half.
        private bool QueryLocalHalf(int contextCount, bool dynamicHalf)
        {
            for (int i = 0; i < contextCount; ++i)
            {
                if (RunQuery(m_LocalContexts[i], true, dynamicHalf).found != 0)
                {
                    return true;
                }
            }
            return false;
        }

        private ShadowCasterQueryOutput RunQuery(in MeshCullingContext context, bool stopAtFirst, bool dynamicHalf)
        {
            MeshEntityGrid grid = m_World.grid;
            MeshPassCache cache = m_World.GetPassCache(m_ShadowPass);
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
            if (dynamicHalf)
            {
                dynamicQueryCount++;
            }
            else
            {
                staticQueryCount++;
            }
#endif
            var output = new NativeArray<ShadowCasterQueryOutput>(1, Allocator.TempJob);
            try
            {
                new ShadowCasterQueryJob
                {
                    stopAtFirst = (byte)(stopAtFirst ? 1 : 0),
                    context = context,
                    requireFlags = cache.desc.requireEntityFlags,
                    setInfo = cache.setInfo,
                    cells = dynamicHalf ? grid.dynamicCells : grid.staticCells,
                    cellEntities = dynamicHalf ? grid.dynamicEntities : grid.staticEntities,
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

        private struct BoundsSlot
        {
            internal ulong lightId, sceneMask;
            internal int staticGrid, dynamicGrid, cullingMask;
            internal uint passRevision, renderingMask;
            internal ShadowCasterQueryOutput staticHalf, dynamicHalf;
            internal int frame;
        }

        private struct LocalSlot
        {
            internal ulong lightId, sceneMask;
            internal int staticGrid, dynamicGrid, cullingMask, flags, tileResolution;
            internal uint passRevision, renderingMask;
            internal float guardTexels, shadowNear, spotAngle;
            internal Vector4 position, forward, right, shape, area;
            // dynamicKnown: dynamicFound is the result at dynamicGrid. False until the dynamic half first runs for this light.
            internal bool staticFound, dynamicFound, dynamicKnown;
            internal int frame;
        }

        // The facts of the light and the pass that both halves depend on. The grid revisions are compared per half.
        private static bool SameBoundsLight(in BoundsSlot slot, uint passRevision, int cullingMask, uint renderingMask)
            => slot.passRevision == passRevision && slot.cullingMask == cullingMask && slot.renderingMask == renderingMask;

        private static bool SameLocalLight(in LocalSlot slot, in LightRecord record, InfinityAdditionalLightData lightData, int cullingMask, uint renderingMask, int tileResolution, float guardTexels,
            uint passRevision)
            => slot.passRevision == passRevision
                && slot.cullingMask == cullingMask && slot.renderingMask == renderingMask
                && slot.tileResolution == tileResolution && slot.guardTexels == guardTexels
                && slot.flags == record.flags && slot.shadowNear == lightData.shadowNearPlane && slot.spotAngle == lightData.spotAngle
                && slot.position == record.positionRange && slot.forward == record.forward && slot.right == record.right
                && slot.shape == record.shape && slot.area == record.area;

        private void CompactBounds(int frame)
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

        private void CompactLocal(int frame)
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

        private static void Add<T>(ref T[] slots, ref int count, T value)
        {
            if (count == slots.Length)
            {
                Array.Resize(ref slots, math.max(4, slots.Length * 2));
            }
            slots[count++] = value;
        }
    }
}
