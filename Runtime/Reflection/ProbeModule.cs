using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using InfinityTech.Core;
using InfinityTech.Component;
using InfinityTech.Rendering.GPUResource;

namespace InfinityTech.Rendering.Reflection
{
    // The per-renderer record of a raster reflection volume (Shaders/Surface/RasterReflection.shader): the volume's
    // ReflectionProbeRecord, one vector per field.
    internal static class ReflectionVolumeShaderIDs
    {
        public static readonly int WorldToBox0 = Shader.PropertyToID("_ReflectionVolumeWorldToBox0");
        public static readonly int WorldToBox1 = Shader.PropertyToID("_ReflectionVolumeWorldToBox1");
        public static readonly int WorldToBox2 = Shader.PropertyToID("_ReflectionVolumeWorldToBox2");
        public static readonly int Extents = Shader.PropertyToID("_ReflectionVolumeExtents");
        public static readonly int Capture = Shader.PropertyToID("_ReflectionVolumeCapture");
        public static readonly int Projection = Shader.PropertyToID("_ReflectionVolumeProjection");
        public static readonly int Parameters = Shader.PropertyToID("_ReflectionVolumeParameters");
    }

    /// <summary>
    /// The reflection module of the scene world: probe extension table, raster reflection volume table, prefiltered probe
    /// atlas, and per-camera clustered <see cref="ReflectionContext"/>. It is the only writer of a raster reflection
    /// volume's renderer property block: for every camera it pins the volume's cube in the atlas and writes the volume's
    /// record when it changed. A volume without a slot (no cube, probes disabled, atlas full) gets a record without a
    /// slice, which the shader skips.
    /// </summary>
    internal sealed class ProbeModule : IDisposable
    {
        public readonly SceneTable<InfinityAdditionalReflectionProbeData> table = new SceneTable<InfinityAdditionalReflectionProbeData>();
        public readonly SceneTable<InfinityRasterReflectionVolume> rasterTable = new SceneTable<InfinityRasterReflectionVolume>();
        public readonly ReflectionProbeAtlas atlas;
        public readonly ReflectionContext context;

        private sealed class VolumeState
        {
            public MeshRenderer renderer;
            public MaterialPropertyBlock block;
            public ReflectionProbeRecord record;
            public bool written;
            public ProbeCubeKey key;
            public bool hasKey;
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
            public bool rejectionReported;
#endif
        }

        private readonly Dictionary<ulong, VolumeState> m_Volumes = new Dictionary<ulong, VolumeState>();

        // Volumes with an atlas slot for this camera: the raster reflection pass records only when one exists.
        public int RasterReflectionCount
        {
            get;
            private set;
        }

        public ProbeModule(ResourcePool resourcePool)
        {
            atlas = new ReflectionProbeAtlas(resourcePool);
            context = new ReflectionContext();
        }

        public void Prepare()
        {
            table.Prepare(InfinityAdditionalReflectionProbeData.s_Registry);
            rasterTable.Prepare(InfinityRasterReflectionVolume.s_Registry);
        }

        public void Commit()
        {
            table.Commit();
            var removedProbes = table.removedIds;
            for (int i = 0; i < removedProbes.Count; ++i)
            {
                atlas.EvictProbe(removedProbes[i]);
            }
            rasterTable.Commit();
            var removedVolumes = rasterTable.removedIds;
            for (int i = 0; i < removedVolumes.Count; ++i)
            {
                RemoveVolume(removedVolumes[i]);
            }
        }

        public void Rollback()
        {
            table.Rollback();
            rasterTable.Rollback();
        }

        // For every camera, after the atlas is configured: slots and records of every registered volume. Each camera acquires
        // again because the atlas transaction is per render call and a failed camera returns its reservations; Acquire
        // queues nothing for a cube already pending this frame, and a record is written only when it changed.
        public void UpdateVolumes(int frame)
        {
            int admitted = 0;
            foreach (InfinityRasterReflectionVolume volume in rasterTable.components)
            {
                ulong id = UnityEntityId.ToUInt64(volume);
                if (!m_Volumes.TryGetValue(id, out VolumeState state))
                {
                    state = CreateVolumeState(id, volume);
                }

                int firstSlice = -1;
                Texture cube = volume.cubemap;
                bool isCube = cube != null && cube.dimension == TextureDimension.Cube;
                if (atlas.Enabled && isCube)
                {
                    var key = new ProbeCubeKey(id, UnityEntityId.ToUInt64(cube));
                    if (state.hasKey && !state.key.Equals(key))
                    {
                        atlas.Unpin(id);
                    }
                    state.key = key;
                    state.hasKey = true;
                    // A cube render texture can change every frame, like a realtime probe.
                    if (atlas.Acquire(key, cube, cube.updateCount, cube is RenderTexture, true, frame, out int slot))
                    {
                        firstSlice = slot * 6;
                        admitted++;
                    }
                }
                else if (state.hasKey)
                {
                    // The cube was cleared or probes were disabled: the slot returns to least-recently-used reuse.
                    atlas.Unpin(id);
                    state.hasKey = false;
                }
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
                // A texture that is not a cube is not a rejection: the inspector warns about it.
                ReportRejection(volume, state, firstSlice >= 0 || !isCube || !atlas.Enabled);
#endif
                WriteRecord(state, VolumeRecord(volume, firstSlice, atlas.MipCount));
            }
            RasterReflectionCount = admitted;
        }

        private VolumeState CreateVolumeState(ulong id, InfinityRasterReflectionVolume volume)
        {
            var state = new VolumeState
            {
                renderer = volume.GetComponent<MeshRenderer>(),
                block = new MaterialPropertyBlock(),
            };
            m_Volumes.Add(id, state);
            return state;
        }

        // The volume no longer draws a reflection: its renderer (if it still exists) gets a record without a slice.
        private void RemoveVolume(ulong id)
        {
            if (!m_Volumes.TryGetValue(id, out VolumeState state))
            {
                return;
            }
            atlas.Unpin(id);
            atlas.EvictProbe(id);
            if (state.renderer != null)
            {
                WriteRecord(state, new ReflectionProbeRecord { parameters = new Vector4(0.0f, -1.0f, 0.0f, 0.0f) });
            }
            m_Volumes.Remove(id);
        }

        private static ReflectionProbeRecord VolumeRecord(InfinityRasterReflectionVolume volume, int firstSlice, int mipCount)
        {
            Transform transform = volume.transform;
            Vector3 center = transform.position;
            Quaternion rotation = transform.rotation;
            Vector3 halfExtents = volume.HalfExtents();
            float smallest = Mathf.Min(halfExtents.x, Mathf.Min(halfExtents.y, halfExtents.z));
            bool sphere = volume.shape == EReflectionVolumeShape.Sphere;
            // The fade band lies inside the drawn box, so the mesh covers the whole influence.
            float blend = Mathf.Clamp(volume.blendDistance, 0.0f, smallest);
            var influence = new ReflectionInfluence
            {
                center = center,
                rotation = rotation,
                extents = halfExtents - Vector3.one * blend,
                sphere = sphere,
                radius = smallest - blend,
                blendDistance = blend,
            };
            // Auto projects onto the whole drawn shape, band included; a sphere proxy without a radius takes the inscribed one.
            EReflectionProjectionProxy proxy = volume.projectionProxy;
            Vector3 boxExtents = volume.projectionBoxExtents;
            float sphereRadius = volume.projectionSphereRadius > 0.0f ? volume.projectionSphereRadius : smallest;
            if (proxy == EReflectionProjectionProxy.Auto)
            {
                proxy = sphere ? EReflectionProjectionProxy.Sphere : EReflectionProjectionProxy.Box;
                boxExtents = halfExtents;
                sphereRadius = smallest;
            }
            var projection = new ReflectionProjection
            {
                proxy = proxy,
                autoProjects = true,
                boxExtents = boxExtents,
                sphereRadius = sphereRadius,
                captureWS = volume.useCustomCaptureOrigin ? center + rotation * volume.captureOriginOffset : center,
            };
            return ReflectionRecordPack.Build(influence, projection, volume.intensity, firstSlice, mipCount, 0.0f);
        }

        private static void WriteRecord(VolumeState state, in ReflectionProbeRecord record)
        {
            if (state.written && record.Equals(state.record))
            {
                return;
            }
            MaterialPropertyBlock block = state.block;
            block.SetVector(ReflectionVolumeShaderIDs.WorldToBox0, record.worldToBox0);
            block.SetVector(ReflectionVolumeShaderIDs.WorldToBox1, record.worldToBox1);
            block.SetVector(ReflectionVolumeShaderIDs.WorldToBox2, record.worldToBox2);
            block.SetVector(ReflectionVolumeShaderIDs.Extents, record.extents);
            block.SetVector(ReflectionVolumeShaderIDs.Capture, record.capture);
            block.SetVector(ReflectionVolumeShaderIDs.Projection, record.projection);
            block.SetVector(ReflectionVolumeShaderIDs.Parameters, record.parameters);
            state.renderer.SetPropertyBlock(block);
            state.record = record;
            state.written = true;
        }

#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
        // Once per rejection: a volume with a cube that found no atlas slot draws nothing until a slot frees.
        private static void ReportRejection(InfinityRasterReflectionVolume volume, VolumeState state, bool admitted)
        {
            if (admitted)
            {
                state.rejectionReported = false;
                return;
            }
            if (!state.rejectionReported)
            {
                state.rejectionReported = true;
                Debug.LogWarning($"InfinityRP: raster reflection volume '{volume.name}' has no reflection probe atlas slot (every slot is pinned or in use this frame). Raise Max Reflection Probes on the pipeline asset.", volume);
            }
        }
#endif

        public void Dispose()
        {
            context.Dispose();
            atlas.Dispose();
            m_Volumes.Clear();
        }
    }
}
