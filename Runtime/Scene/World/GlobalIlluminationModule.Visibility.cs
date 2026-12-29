using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;
using InfinityTech.Component;
using InfinityTech.Core;
using InfinityTech.Core.Geometry;
using InfinityTech.Rendering.GlobalIllumination;
using InfinityTech.Rendering.LightPipeline;
using InfinityTech.Rendering.MeshPipeline;
using NVector3 = System.Numerics.Vector3;

namespace InfinityTech.Rendering.SceneModules
{
    // Light visibility beyond the cooked values: the occluders whose change restales runs, and the ShadowMap producer's light
    // views. The occluders of V(surfel, light) are one set for every producer: geometry that affects indirect lighting and
    // casts shadows (mesh entities flagged AffectIndirect and CastShadow, native renderers that cast shadows), filtered by
    // the light's culling mask and caster layers; the bake cooks its static part, the runtime producers see all of it.
    internal sealed partial class GlobalIlluminationModule
    {
        // Changed boxes beyond this many restale runs as their union: the test stays bounded however much moves at once.
        private const int MaxChangedOccluders = 32;
        // The ShadowMap producer's views per frame (one point light's six faces, a spot light's one, or one per page of a
        // directional light) and how far toward a directional light its view reaches for occluders.
        public const int MaxShadowViews = 6;
        private const float DirectionalOccluderReach = 1000.0f;

        private struct NativeOccluderSeen
        {
            public uint generation;
            public int contentVersion, recordVersion, poseVersion;
            public bool occluder;
            // A static shadow caster is in the bake's occluder set; any other occluder only the runtime producers see.
            public bool staticShadowCaster;
            public Bounds bounds;
        }

        // Moving mesh entities that affect indirect lighting (transport geometry), and whether each also occludes (casts shadows).
        private readonly Dictionary<ulong, (BoundingBox box, bool occluder)> m_DynamicOccluders = new Dictionary<ulong, (BoundingBox, bool)>(256);
        private readonly HashSet<ulong> m_SeenDynamicOccluders = new HashSet<ulong>();
        private readonly List<ulong> m_LeftDynamicOccluders = new List<ulong>(16);
        private readonly List<NativeOccluderSeen> m_NativeOccluders = new List<NativeOccluderSeen>(128);
        private readonly List<(NVector3 min, NVector3 max)> m_ChangedOccluders = new List<(NVector3, NVector3)>(MaxChangedOccluders);
        private int m_SeenDynamicGridRevision = -1, m_SeenStructuralRevision = -1, m_SeenNativeRevision = -1;

        private NativeArray<GlobalIlluminationShadowView> m_ShadowViews;
        private readonly Matrix4x4[] m_ShadowCullingMatrices = new Matrix4x4[MaxShadowViews];
        private readonly Vector4[] m_ShadowCasterLights = new Vector4[MaxShadowViews];
        private int m_ShadowViewCount;
        // The face resolution of this frame's views: the setting, lowered so the views' row (MaxShadowViews faces side by
        // side) fits the device's texture size.
        private int m_ShadowResolution;
        // The world light the ShadowMap producer refreshes this frame (-1: none) and the next one it considers.
        private int m_ShadowLight = -1, m_ShadowLightCursor;
        // Per directory page: its view of a directional shadow light this frame, -1 when it has none.
        private int[] m_ShadowPageViews = Array.Empty<int>();
        private NativeList<uint4> m_ShadowWork;
        private int m_MaxShadowSegment;

        public NativeArray<GlobalIlluminationShadowView> shadowViews => m_ShadowViews.GetSubArray(0, m_ShadowViewCount);
        public int shadowLight => m_ShadowLight;
        public NativeArray<uint4> shadowWork => m_ShadowWork.AsArray();
        public int maxShadowSegment => m_MaxShadowSegment;
        public int shadowResolution => m_ShadowResolution;
        public Matrix4x4 ShadowCullingMatrix(int view) => m_ShadowCullingMatrices[view];
        public Vector4 ShadowCasterLight(int view) => m_ShadowCasterLights[view];

        // ---- Occluder changes ------------------------------------------------------------------------------------------

        // The boxes (old and new poses) of every occluder that appeared, left, moved or changed since the last frame.
        private void CollectOccluderChanges(MeshWorld meshes, NativeRendererTable natives)
        {
            m_ChangedOccluders.Clear();
            if (meshes.dynamicGridRevision != m_SeenDynamicGridRevision || meshes.structuralRevision != m_SeenStructuralRevision)
            {
                m_SeenDynamicGridRevision = meshes.dynamicGridRevision;
                m_SeenStructuralRevision = meshes.structuralRevision;
                CollectDynamicOccluders(meshes);
            }
            if (natives.revision != m_SeenNativeRevision)
            {
                m_SeenNativeRevision = natives.revision;
                CollectNativeOccluders(natives);
            }
            MergeBoxes(m_ChangedOccluders);
        }

        // Too many boxes to test each become their union.
        private static void MergeBoxes(List<(NVector3 min, NVector3 max)> boxes)
        {
            if (boxes.Count <= MaxChangedOccluders)
            {
                return;
            }
            (NVector3 min, NVector3 max) = boxes[0];
            foreach ((NVector3 boxMin, NVector3 boxMax) in boxes)
            {
                min = NVector3.Min(min, boxMin);
                max = NVector3.Max(max, boxMax);
            }
            boxes.Clear();
            boxes.Add((min, max));
        }

        private void CollectDynamicOccluders(MeshWorld meshes)
        {
            NativeArray<MeshEntity> entities = meshes.entities;
            NativeArray<uint> generations = meshes.entityGenerations;
            NativeArray<BoundingBox> bounds = meshes.entityBounds;
            NativeArray<int> dynamicToEntity = meshes.dynamicToEntity;
            const EMeshEntityFlags transport = EMeshEntityFlags.Visible | EMeshEntityFlags.AffectIndirect;
            m_SeenDynamicOccluders.Clear();
            for (int d = 0; d < dynamicToEntity.Length; ++d)
            {
                int entity = dynamicToEntity[d];
                EMeshEntityFlags flags = entities[entity].desc.flags;
                if ((flags & transport) != transport)
                {
                    continue;
                }
                bool occluder = (flags & EMeshEntityFlags.CastShadow) != 0;
                ulong handle = ((ulong)generations[entity] << 32) | (uint)entity;
                BoundingBox box = bounds[entity];
                m_SeenDynamicOccluders.Add(handle);
                if (m_DynamicOccluders.TryGetValue(handle, out (BoundingBox box, bool occluder) previous))
                {
                    if (previous.box.Equals(box) && previous.occluder == occluder)
                    {
                        continue;
                    }
                    AddChanged(previous.box, previous.occluder, true);
                }
                AddChanged(box, occluder, true);
                m_DynamicOccluders[handle] = (box, occluder);
            }
            m_LeftDynamicOccluders.Clear();
            foreach (KeyValuePair<ulong, (BoundingBox box, bool occluder)> pair in m_DynamicOccluders)
            {
                if (!m_SeenDynamicOccluders.Contains(pair.Key))
                {
                    m_LeftDynamicOccluders.Add(pair.Key);
                    AddChanged(pair.Value.box, pair.Value.occluder, true);
                }
            }
            foreach (ulong handle in m_LeftDynamicOccluders)
            {
                m_DynamicOccluders.Remove(handle);
            }
        }

        private void CollectNativeOccluders(NativeRendererTable natives)
        {
            for (int slot = 0; slot < natives.slotCount; ++slot)
            {
                if (slot == m_NativeOccluders.Count)
                {
                    m_NativeOccluders.Add(default);
                }
                NativeRenderer entry = natives[slot];
                NativeOccluderSeen seen = m_NativeOccluders[slot];
                if (seen.generation == entry.generation && seen.contentVersion == entry.contentVersion && seen.recordVersion == entry.recordVersion
                    && seen.poseVersion == entry.poseVersion)
                {
                    continue;
                }
                bool occluder = entry.live && entry.active && entry.castsShadow;
                // A native renderer is transport geometry when it is a static shadow caster that casts shadows.
                if (seen.occluder)
                {
                    AddChanged(seen.bounds, seen.staticShadowCaster);
                }
                if (occluder)
                {
                    AddChanged(entry.bounds, entry.staticShadowCaster);
                }
                m_NativeOccluders[slot] = new NativeOccluderSeen
                {
                    generation = entry.generation,
                    contentVersion = entry.contentVersion,
                    recordVersion = entry.recordVersion,
                    poseVersion = entry.poseVersion,
                    occluder = occluder,
                    staticShadowCaster = entry.staticShadowCaster,
                    bounds = entry.bounds,
                };
            }
        }

        private void AddChanged(in BoundingBox box, bool occluder, bool transport)
        {
            AddChanged(ToNumerics(box.center - box.extents), ToNumerics(box.center + box.extents), occluder, transport);
        }

        private void AddChanged(in Bounds box, bool transport)
        {
            AddChanged(new NVector3(box.min.x, box.min.y, box.min.z), new NVector3(box.max.x, box.max.y, box.max.z), true, transport);
        }

        private void AddChanged(NVector3 min, NVector3 max, bool occluder, bool transport)
        {
            if (occluder)
            {
                m_ChangedOccluders.Add((min, max));
            }
            if (transport)
            {
                AddChangedTransport(min, max);
            }
        }

        private static NVector3 ToNumerics(float3 value) => new NVector3(value.x, value.y, value.z);

        // Every run of a resident page whose light a changed occluder may shadow there is no longer current.
        private void RestaleOccludedRuns(LightModule lights)
        {
            if (m_ChangedOccluders.Count == 0)
            {
                return;
            }
            NativeArray<LightRecord> records = lights.worldRecords;
            for (int page = 0; page < m_Directory.pageCount; ++page)
            {
                List<int> pageRuns = m_PageRuns[page];
                if (pageRuns == null || m_Residency.StagedLevel(page) == EPageResidency.None)
                {
                    continue;
                }
                NVector3 pageMin = PageAddress.OriginOf(m_Directory.pages[page].coord);
                NVector3 pageMax = pageMin + new NVector3(PageAddress.PageSize);
                foreach (int run in pageRuns)
                {
                    VisibilityRun record = m_Runs.Run(run);
                    int worldIndex = lights.ResolveWorldIndex(record.lightKey);
                    if (!record.castsShadow || worldIndex < 0)
                    {
                        continue;
                    }
                    LightRecord light = records[worldIndex];
                    foreach ((NVector3 min, NVector3 max) in m_ChangedOccluders)
                    {
                        if (Affects(light, pageMin, pageMax, min, max))
                        {
                            m_Runs.Restale(run);
                            ++m_Counters.visibilityRunsRestaledByOccluders;
                            break;
                        }
                    }
                }
            }
        }

        // Whether an occluder only the runtime producers see (a moving mesh entity, a native renderer that is not a static
        // shadow caster) may shadow the light at the page: cooked values there miss it.
        private bool RuntimeOccludersAffect(int page, in LightRecord light)
        {
            NVector3 pageMin = PageAddress.OriginOf(m_Directory.pages[page].coord);
            NVector3 pageMax = pageMin + new NVector3(PageAddress.PageSize);
            foreach ((BoundingBox box, bool occluder) in m_DynamicOccluders.Values)
            {
                if (occluder && Affects(light, pageMin, pageMax, ToNumerics(box.center - box.extents), ToNumerics(box.center + box.extents)))
                {
                    return true;
                }
            }
            foreach (NativeOccluderSeen seen in m_NativeOccluders)
            {
                if (seen.occluder && !seen.staticShadowCaster
                    && Affects(light, pageMin, pageMax, new NVector3(seen.bounds.min.x, seen.bounds.min.y, seen.bounds.min.z), new NVector3(seen.bounds.max.x, seen.bounds.max.y, seen.bounds.max.z)))
                {
                    return true;
                }
            }
            return false;
        }

        // VisibilityDirty for one light: a directional light by its direction and angular radius, a local one by a sphere
        // around its position that holds the whole emitter (disc or sphere radius, half a tube's length, half a rect's or a
        // box spot's diagonal).
        private static bool Affects(in LightRecord light, NVector3 pageMin, NVector3 pageMax, NVector3 min, NVector3 max)
        {
            if (light.IsDirectional)
            {
                return VisibilityDirty.AffectsDirectional(-new NVector3(light.forward.x, light.forward.y, light.forward.z), light.shape.w, pageMin, pageMax, min, max);
            }
            float emitter = Math.Max(light.shape.x, 0.0f) + 0.5f * Math.Max(light.shape.z, 0.0f);
            if ((light.flags & (LightRecordFlags.Planar | LightRecordFlags.SpotBox)) != 0)
            {
                emitter = Math.Max(emitter, 0.5f * MathF.Sqrt(light.area.x * light.area.x + light.area.y * light.area.y));
            }
            return VisibilityDirty.AffectsLocal(new NVector3(light.positionRange.x, light.positionRange.y, light.positionRange.z), emitter, pageMin, pageMax, min, max);
        }

        // ---- ShadowMap producer --------------------------------------------------------------------------------------

        private void CreateShadowFrame()
        {
            m_ShadowViews = new NativeArray<GlobalIlluminationShadowView>(MaxShadowViews, Allocator.Persistent);
            m_ShadowWork = new NativeList<uint4>(64, Allocator.Persistent);
        }

        private void DisposeShadowFrame()
        {
            if (m_ShadowViews.IsCreated)
            {
                m_ShadowViews.Dispose();
                m_ShadowWork.Dispose();
            }
        }

        // Picks the light the ShadowMap producer refreshes this frame, the next after the last one in world order that has a
        // stale or unproduced run on a resident page, and builds its views (a local light's whole frustum; a directional
        // light's views are added per page as its segments are taken).
        private void BeginShadowFrame(LightModule lights)
        {
            m_ShadowWork.Clear();
            m_ShadowViewCount = 0;
            m_MaxShadowSegment = 0;
            m_ShadowLight = -1;
            if (m_VisibilityBackend != EVisibilityBackend.ShadowMap || settings.visibilitySurfelsPerFrame <= 0)
            {
                return;
            }
            m_ShadowResolution = Math.Min(settings.visibilityMapResolution, SystemInfo.maxTextureSize / MaxShadowViews);
            if (m_ShadowPageViews.Length != m_Directory.pageCount)
            {
                m_ShadowPageViews = new int[m_Directory.pageCount];
            }
            Array.Fill(m_ShadowPageViews, -1);
            int best = -1, wrapped = -1;
            for (int page = 0; page < m_Directory.pageCount; ++page)
            {
                List<int> pageRuns = m_PageRuns[page];
                if (pageRuns == null || m_Residency.StagedLevel(page) == EPageResidency.None)
                {
                    continue;
                }
                foreach (int run in pageRuns)
                {
                    VisibilityRun record = m_Runs.Run(run);
                    int worldIndex = lights.ResolveWorldIndex(record.lightKey);
                    if (worldIndex < 0 || record.valueBase < 0)
                    {
                        continue;
                    }
                    // A run that takes its cooked values this frame needs no refresh.
                    EVisibilityRunState state = m_Runs.Evaluate(run, lights.worldVisibilityHashes[worldIndex], (uint)m_StaticCasterRevision);
                    if ((state != EVisibilityRunState.Stale && state != EVisibilityRunState.Unproduced) || m_CookedThisFrame.Contains(run))
                    {
                        continue;
                    }
                    if (worldIndex >= m_ShadowLightCursor && (best < 0 || worldIndex < best))
                    {
                        best = worldIndex;
                    }
                    if (wrapped < 0 || worldIndex < wrapped)
                    {
                        wrapped = worldIndex;
                    }
                }
            }
            m_ShadowLight = best >= 0 ? best : wrapped;
            if (m_ShadowLight < 0)
            {
                return;
            }
            m_ShadowLightCursor = m_ShadowLight + 1;
            LightRecord light = lights.worldRecords[m_ShadowLight];
            if (light.IsDirectional)
            {
                return;
            }
            InfinityAdditionalLightData data = lights.worldLights[m_ShadowLight];
            int faces = LightRecordPack.LocalShadowSliceCount(light);
            for (int face = 0; face < faces; ++face)
            {
                ShadowAllocator.LocalShadowViewProjection frustum = ShadowAllocator.LocalShadowFrustum(light, data.shadowNearPlane, data.spotAngle, face, m_ShadowResolution, 1.0f);
                AddShadowView(frustum.view, frustum.projection, frustum.orthographic,
                    new Vector4(light.positionRange.x, light.positionRange.y, light.positionRange.z, 1.0f));
            }
        }

        // A directional light's view of one page: an orthographic box around the page that reaches toward the light.
        private int ResolveDirectionalView(int page, in LightRecord light)
        {
            if (m_ShadowPageViews[page] >= 0 || m_ShadowViewCount >= MaxShadowViews)
            {
                return m_ShadowPageViews[page];
            }
            NVector3 origin = PageAddress.OriginOf(m_Directory.pages[page].coord);
            float half = 0.5f * PageAddress.PageSize;
            var center = new Vector3(origin.X + half, origin.Y + half, origin.Z + half);
            var forward = new Vector3(light.forward.x, light.forward.y, light.forward.z);
            Vector3 up = Mathf.Abs(forward.y) < 0.9f ? Vector3.up : Vector3.right;
            float radius = Mathf.Sqrt(3.0f) * half;
            Matrix4x4 view = ShadowAllocator.WorldToView(center - forward * (DirectionalOccluderReach + radius), forward, up);
            Matrix4x4 projection = Matrix4x4.Ortho(-radius, radius, -radius, radius, 0.0f, DirectionalOccluderReach + 2.0f * radius);
            m_ShadowPageViews[page] = AddShadowView(view, projection, true, new Vector4(-forward.x, -forward.y, -forward.z, 0.0f));
            return m_ShadowPageViews[page];
        }

        private int AddShadowView(in Matrix4x4 view, in Matrix4x4 projection, bool orthographic, Vector4 casterLight)
        {
            int index = m_ShadowViewCount++;
            int resolution = m_ShadowResolution;
            m_ShadowViews[index] = new GlobalIlluminationShadowView
            {
                worldToShadow = ShadowAllocator.MakeShadowMatrix(projection, view),
                // The view's tile in atlas pixels: the views lie side by side in one row.
                tileRect = new Vector4(index * resolution, 0.0f, resolution, resolution),
                parameters = new Vector4(2.0f / (Mathf.Abs(projection.m11) * resolution), orthographic ? 1.0f : 0.0f, resolution,
                    (SystemInfo.usesReversedZBuffer ? 1.0f : 0.0f) + (SystemInfo.graphicsUVStartsAtTop ? 2.0f : 0.0f)),
            };
            m_ShadowCullingMatrices[index] = projection * view;
            m_ShadowCasterLights[index] = casterLight;
            return index;
        }

        // A segment of a stale or unproduced run of this frame's shadow light: its surfels resolve against the light's views
        // (a local light's face by direction, a directional light's view of the run's page).
        private bool TryShadowSegment(int slot, int page, in VisibilityRun record, int worldIndex, LightModule lights, int count)
        {
            if (worldIndex != m_ShadowLight)
            {
                return false;
            }
            LightRecord light = lights.worldRecords[worldIndex];
            int firstView = 0, viewCount = m_ShadowViewCount;
            if (light.IsDirectional)
            {
                firstView = ResolveDirectionalView(page, light);
                viewCount = 1;
                if (firstView < 0)
                {
                    return false;
                }
            }
            m_ShadowWork.Add(new uint4((uint)slot, (uint)record.valueBase, (uint)worldIndex, (uint)firstView));
            m_ShadowWork.Add(new uint4((uint)viewCount, (uint)record.sweepCursor, (uint)count, 0u));
            m_MaxShadowSegment = Math.Max(m_MaxShadowSegment, count);
            return true;
        }
    }
}
