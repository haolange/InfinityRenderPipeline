using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Jobs;
using InfinityTech.Core;
using InfinityTech.Component;
using InfinityTech.Rendering.GPUResource;
using InfinityTech.Rendering.MeshPipeline;

namespace InfinityTech.Rendering.LightPipeline
{
    /// <summary>
    /// The light module of the scene world. Persistent layer: the light table (light entity id to its additional data,
    /// derived from the component registry), the world light set (one LightRecord per committed light with a valid shape,
    /// camera-independent, which global illumination reads), the cookie atlas and the cached local shadow atlas. View layer:
    /// the light context, rebuilt for each camera from that camera's culling results by copying world records and patching
    /// the per-view fields, valid until the next camera builds it. Shadow casters are the members of the pipeline's shadow
    /// caster pass, which the module receives at construction.
    /// </summary>
    internal sealed class LightModule : IDisposable
    {
        public readonly SceneTable<InfinityAdditionalLightData> table = new SceneTable<InfinityAdditionalLightData>();
        public readonly LightCookieAtlas cookieAtlas;
        public readonly LocalShadowCache shadowCache;
        public readonly LightContext context;
        // The mesh pass whose members cast shadows, in the scene world's pass table; LightContext.Build reads it next to the
        // mesh world.
        public readonly MeshPassId shadowCasterPass;

        // The longest own shadow distance of the committed local lights and the version it was derived at: the table's
        // revision (membership) and the lights' edit revision.
        private float m_LongestShadowDistance;
        private int m_LongestShadowDistanceTableRevision = -1;
        private int m_LongestShadowDistanceEditRevision = -1;

        // The world light set, in committed table order: its lights, their records and poses, and the index of each light id.
        // Membership (every committed light) is rebuilt when the table publishes a new revision; records are packed again
        // when a light is edited (InfinityAdditionalLightData.s_Revision) or its native Light is switched on or off; poses,
        // the component's public fields and the native enabled state are read every frame. A light whose shape is invalid
        // stays a member without a usable record, so fixing the shape brings it back at the next edit revision.
        private readonly List<InfinityAdditionalLightData> m_WorldLights = new List<InfinityAdditionalLightData>(64);
        private readonly Dictionary<ulong, int> m_WorldIndexById = new Dictionary<ulong, int>(64);
        private NativeList<LightRecord> m_WorldRecords = new NativeList<LightRecord>(64, Allocator.Persistent);
        // Per world light: the native culling mask (read again at repack, the edit rate) and the visibility hash of its pose.
        private readonly List<int> m_WorldCullingMasks = new List<int>(64);
        private readonly List<ulong> m_WorldVisibilityHashes = new List<ulong>(64);
        // Per world light: the shape packed into a record, and the native Light is enabled (a disabled light keeps its
        // record with zero radiance, so world readers that do not cull, such as global illumination, drop it).
        private readonly List<bool> m_WorldValid = new List<bool>(64);
        private readonly List<bool> m_WorldEnabled = new List<bool>(64);
        private int m_FirstDirectionalIndex = -1;
        private NativeArray<float4x4> m_WorldPoses;
        private TransformAccessArray m_WorldTransforms;
        private int m_WorldTableRevision = -1;
        private int m_WorldEditRevision = -1;
        private int m_WorldSunIndex = -1;

        // Committed lights, their records (world pose, no distance fade, no per-view fields) and the world sun:
        // RenderSettings.sun when it is a usable directional light of the set, otherwise the first one; -1 without one.
        public IReadOnlyList<InfinityAdditionalLightData> worldLights => m_WorldLights;
        public NativeArray<LightRecord> worldRecords => m_WorldRecords.AsArray();
        public int worldSunIndex => m_WorldSunIndex;
        // LightRecordPack.ResolveVisibilityHash of each world light at this frame's pose.
        public IReadOnlyList<ulong> worldVisibilityHashes => m_WorldVisibilityHashes;
        // The native culling mask of each world light, read at repack.
        public IReadOnlyList<int> worldCullingMasks => m_WorldCullingMasks;
        // False for a member whose shape packs no record (ResolveWorldIndex then returns -1 for it).
        public IReadOnlyList<bool> worldValid => m_WorldValid;

        public LightModule(ResourcePool resourcePool, MeshPassId shadowCasterPass)
        {
            this.shadowCasterPass = shadowCasterPass;
            cookieAtlas = new LightCookieAtlas(resourcePool);
            shadowCache = new LocalShadowCache(resourcePool);
            context = new LightContext();
        }

        public void Prepare() => table.Prepare(InfinityAdditionalLightData.s_Registry);

        public void Commit()
        {
            table.Commit();
            var removedLights = table.removedIds;
            for (int i = 0; i < removedLights.Count; ++i)
            {
                shadowCache.EvictLight(removedLights[i]);
            }
        }

        public void Rollback() => table.Rollback();

        // The world light set index of a committed light id, or -1 when the light is not in the set (not committed, or an
        // invalid shape).
        public int ResolveWorldIndex(ulong lightId) => m_WorldIndexById.TryGetValue(lightId, out int index) && m_WorldValid[index] ? index : -1;

        /// <summary>
        /// Brings the world light set up to the committed table: membership on a new table revision, records on a light edit,
        /// poses every frame (one transform job). Called once per frame after the scene world commits, before any graph.
        /// </summary>
        public void UpdateWorld()
        {
            int editRevision = InfinityAdditionalLightData.s_Revision;
            bool membershipChanged = m_WorldTableRevision != table.revision;
            if (membershipChanged)
            {
                RebuildWorldMembership();
                m_WorldTableRevision = table.revision;
            }
            if (m_WorldLights.Count == 0)
            {
                m_WorldEditRevision = editRevision;
                return;
            }

            new LightPoseJob { poses = m_WorldPoses }.Schedule(m_WorldTransforms).Complete();
            bool repack = membershipChanged || m_WorldEditRevision != editRevision;
            if (repack)
            {
                m_FirstDirectionalIndex = -1;
            }
            for (int i = 0; i < m_WorldLights.Count; ++i)
            {
                Matrix4x4 pose = m_WorldPoses[i];
                InfinityAdditionalLightData light = m_WorldLights[i];
                // A light destroyed after the commit leaves the table at the next scene transaction.
                if (!light)
                {
                    m_WorldValid[i] = false;
                    continue;
                }
                Light native = light.attachedLight;
                bool enabled = native.enabled;
                LightRecord record;
                if (repack || enabled != m_WorldEnabled[i])
                {
                    m_WorldValid[i] = LightRecordPack.PackWorld(light, pose, out record);
                    m_WorldCullingMasks[i] = native.cullingMask;
                    m_WorldEnabled[i] = enabled;
                    if (!enabled)
                    {
                        record.radiance = new Vector4(0.0f, 0.0f, 0.0f, record.radiance.w);
                    }
                }
                else
                {
                    record = m_WorldRecords[i];
                    LightRecordPack.ApplyPose(ref record, pose);
                    LightRecordPack.ApplyPublicFields(ref record, light);
                }
                m_WorldRecords[i] = record;
                m_WorldVisibilityHashes[i] = LightRecordPack.ResolveVisibilityHash(record, light.castShadows, light.shadowLayer, m_WorldCullingMasks[i]);
                if (repack && m_FirstDirectionalIndex < 0 && m_WorldValid[i] && record.IsDirectional)
                {
                    m_FirstDirectionalIndex = i;
                }
            }
            m_WorldEditRevision = editRevision;

            // The sun follows RenderSettings every frame: the setting changes without a light edit.
            Light sun = RenderSettings.sun;
            int sunIndex = sun != null ? ResolveWorldIndex(UnityEntityId.ToUInt64(sun)) : -1;
            m_WorldSunIndex = sunIndex >= 0 && m_WorldRecords[sunIndex].IsDirectional ? sunIndex : m_FirstDirectionalIndex;
        }

        private void RebuildWorldMembership()
        {
            m_WorldLights.Clear();
            m_WorldIndexById.Clear();
            m_WorldRecords.Clear();
            m_WorldCullingMasks.Clear();
            m_WorldVisibilityHashes.Clear();
            m_WorldValid.Clear();
            m_WorldEnabled.Clear();
            m_WorldSunIndex = -1;
            foreach (InfinityAdditionalLightData data in table.components)
            {
                // A light destroyed after the commit leaves the table at the next scene transaction; it no longer exists.
                if (!data)
                {
                    continue;
                }
                m_WorldIndexById.Add(data.lightId, m_WorldLights.Count);
                m_WorldLights.Add(data);
                m_WorldRecords.Add(default);
                m_WorldCullingMasks.Add(0);
                m_WorldVisibilityHashes.Add(0);
                m_WorldValid.Add(false);
                m_WorldEnabled.Add(false);
            }

            if (m_WorldPoses.IsCreated && m_WorldPoses.Length < m_WorldLights.Count)
            {
                m_WorldPoses.Dispose();
            }
            if (!m_WorldPoses.IsCreated)
            {
                m_WorldPoses = new NativeArray<float4x4>(math.max(8, math.ceilpow2(m_WorldLights.Count)), Allocator.Persistent);
            }
            if (m_WorldTransforms.isCreated)
            {
                m_WorldTransforms.Dispose();
            }
            m_WorldTransforms = new TransformAccessArray(math.max(1, m_WorldLights.Count));
            foreach (InfinityAdditionalLightData data in m_WorldLights)
            {
                m_WorldTransforms.Add(data.transform);
            }
        }

        /// <summary>
        /// The longest shadow distance a committed local light sets, 0 when none sets one. Culling reaches it so a light that
        /// outranges the asset's Shadow Distance keeps its casters. Derived again only when the table publishes a new
        /// membership or a light is edited.
        /// </summary>
        public float ResolveLongestShadowDistance()
        {
            int editRevision = InfinityAdditionalLightData.s_Revision;
            if (m_LongestShadowDistanceTableRevision == table.revision && m_LongestShadowDistanceEditRevision == editRevision)
            {
                return m_LongestShadowDistance;
            }
            float longest = 0.0f;
            foreach (InfinityAdditionalLightData data in table.components)
            {
                // A light destroyed after the commit leaves the table at the next scene transaction; it no longer exists.
                if (!data)
                {
                    continue;
                }
                float own = InfinityAdditionalLightData.ResolveShadowDistance(data, 0.0f);
                if (own > longest && data.shape.kind == ELightKind.Local)
                {
                    longest = own;
                }
            }
            m_LongestShadowDistance = longest;
            m_LongestShadowDistanceTableRevision = table.revision;
            m_LongestShadowDistanceEditRevision = editRevision;
            return longest;
        }

        public void Dispose()
        {
            if (m_WorldRecords.IsCreated)
            {
                m_WorldRecords.Dispose();
            }
            if (m_WorldPoses.IsCreated)
            {
                m_WorldPoses.Dispose();
            }
            if (m_WorldTransforms.isCreated)
            {
                m_WorldTransforms.Dispose();
            }
            context.Dispose();
            shadowCache.Dispose();
            cookieAtlas.Dispose();
        }
    }
}
