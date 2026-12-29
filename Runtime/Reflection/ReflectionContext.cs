using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;
using InfinityTech.Component;
using InfinityTech.Core;
using InfinityTech.Rendering.RenderGraph;
using InfinityTech.Rendering.Spatial;

namespace InfinityTech.Rendering.Reflection
{
    internal static class ReflectionShaderIDs
    {
        public static readonly int ReflectionProbes = Shader.PropertyToID("SRV_ReflectionProbes");
        public static readonly int ProbeClusterHeaders = Shader.PropertyToID("SRV_ProbeClusterHeaders");
        public static readonly int ProbeClusterIndices = Shader.PropertyToID("SRV_ProbeClusterIndices");
        public static readonly int ReflectionProbeAtlas = Shader.PropertyToID("SRV_ReflectionProbeAtlas");
        public static readonly GlobalKeyword ReflectionProbesKeyword = GlobalKeyword.Create("INFINITY_REFLECTION_PROBES");

        public static readonly RGResourceKey ReflectionProbeBuffer = new RGResourceKey("_ReflectionProbeBuffer");
        public static readonly RGResourceKey ProbeClusterHeaderBuffer = new RGResourceKey("_ProbeClusterHeaderBuffer");
        public static readonly RGResourceKey ProbeClusterIndexBuffer = new RGResourceKey("_ProbeClusterIndexBuffer");
    }

    // One prefiltered atlas cube placed in the world: a reflection probe of the camera's priority-ordered list (higher
    // importance, then smaller volume) or a raster reflection volume (ProbeModule). ReflectionRecordPack builds both.
    // GPU-RECORD: ReflectionProbeRecord Shaders/Library/Lighting/ReflectionProjection.hlsl
    [StructLayout(LayoutKind.Sequential)]
    internal struct ReflectionProbeRecord : IEquatable<ReflectionProbeRecord>
    {
        // World to influence-box space (rows of a 3x4 affine).
        public Vector4 worldToBox0;
        public Vector4 worldToBox1;
        public Vector4 worldToBox2;
        // xyz = influence half extents including the blend band (sphere: radius in x); w = blend distance.
        public Vector4 extents;
        // xyz = capture position in box space; w = projection proxy: 0 none, 1 box, 2 sphere.
        public Vector4 capture;
        // xyz = projection half extents (sphere: radius in x); w = distance fade-out [0..1), 0 = full visibility.
        public Vector4 projection;
        // x = intensity (HDR decode multiplier); y = first atlas slice, negative without a slot; z = atlas mip count - 1;
        // w = 1 sphere influence.
        public Vector4 parameters;

        // Exact, like GetHashCode (Vector4 == compares within 1e-5).
        public bool Equals(ReflectionProbeRecord other) => worldToBox0.Equals(other.worldToBox0) && worldToBox1.Equals(other.worldToBox1)
            && worldToBox2.Equals(other.worldToBox2) && extents.Equals(other.extents) && capture.Equals(other.capture)
            && projection.Equals(other.projection) && parameters.Equals(other.parameters);

        public override bool Equals(object obj) => obj is ReflectionProbeRecord other && Equals(other);

        public override int GetHashCode() => HashCode.Combine(worldToBox0, worldToBox1, worldToBox2, extents, capture, projection, parameters);
    }

    // Camera-constant reflection cluster parameters uploaded once before the camera graph and bound globally.
    // GPU-RECORD: ReflectionUniform Shaders/Library/Lighting/ReflectionProbes.hlsl
    [StructLayout(LayoutKind.Sequential)]
    internal struct ReflectionUniform
    {
        public Vector4 clusterParams;
        public Vector4 zSliceParams;
        public int probeCount;
        public int padding0;
        public int padding1;
        public int padding2;
    }

    /// <summary>
    /// Per-camera view layer for reflection probes, built on the shared SpatialClusterIndex to preserve priority order.
    /// </summary>
    internal sealed class ReflectionContext : IDisposable
    {
        public const int ClusterTileSize = 64;
        public const int ClusterZSlices = 16;

        private static readonly int s_ProbeStride = Marshal.SizeOf<ReflectionProbeRecord>();

        private struct ProbeCandidate
        {
            // A visible reflection probe, or (visibleIndex < 0) the produced cube at producedIndex.
            public int visibleIndex;
            public int producedIndex;
            public bool containsCamera;
            public int importance;
            public float sqrDistance;
            public float volume;
            public bool sphere;
            public float radius;
            public float blend;
            public float fadeOut;
            public Vector3 center;
            public Vector3 extents;
            public Quaternion rotation;
            public InfinityAdditionalReflectionProbeData ext;
            public int4 rect;
            public float2 depthRange;
        }

        private struct AdmittedProbe
        {
            public int importance;
            public float volume;
            public ReflectionProbeRecord record;
            public int4 rect;
            public float2 depthRange;
        }

        private readonly SpatialClusterIndex m_ClusterIndex = new SpatialClusterIndex();
        private readonly List<ReflectionProbeRecord> m_Probes = new List<ReflectionProbeRecord>();
        private readonly List<ProbeCandidate> m_Candidates = new List<ProbeCandidate>(64);
        private readonly List<AdmittedProbe> m_Admitted = new List<AdmittedProbe>(64);
        private readonly List<GraphicsBuffer> m_RetiredBuffers = new List<GraphicsBuffer>();
        private ReflectionProbeRecord[] m_ProbeUpload = new ReflectionProbeRecord[1];
        private GraphicsBuffer m_ProbeBuffer;
        private int m_ProbeCapacity;
        private int m_RasterReflectionCount;

        private readonly Comparison<ProbeCandidate> m_AdmissionComparison;
        private readonly Comparison<AdmittedProbe> m_BlendComparison;

        internal ReflectionContext()
        {
            m_ProbeCapacity = 1;
            m_ProbeBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, m_ProbeCapacity, s_ProbeStride);
            m_AdmissionComparison = CompareCandidatesForAdmission;
            m_BlendComparison = CompareAdmittedForBlending;
        }

        internal int ProbeCount => m_Probes.Count;
        internal int RasterReflectionCount => m_RasterReflectionCount;
        internal int ClusterCount => m_ClusterIndex.ClusterCount;
        internal int ClusterIndexCount => m_ClusterIndex.IndexCount;
        internal GraphicsBuffer ProbeBuffer => m_ProbeBuffer;
        internal GraphicsBuffer ClusterHeaderBuffer => m_ClusterIndex.HeaderBuffer;
        internal GraphicsBuffer ClusterIndexBuffer => m_ClusterIndex.IndexBuffer;
        internal int FirstSlice(int index) => (int)m_Probes[index].parameters.y;

        internal void FlushRetiredBuffers()
        {
            for (int i = 0; i < m_RetiredBuffers.Count; ++i)
            {
                m_RetiredBuffers[i].Release();
            }
            m_RetiredBuffers.Clear();
            m_ClusterIndex.FlushRetired();
        }

        private static int CompareCandidatesForAdmission(ProbeCandidate a, ProbeCandidate b)
        {
            if (a.containsCamera != b.containsCamera)
            {
                return a.containsCamera ? -1 : 1;
            }
            if (a.importance != b.importance)
            {
                return b.importance.CompareTo(a.importance);
            }
            int distanceOrder = a.sqrDistance.CompareTo(b.sqrDistance);
            return distanceOrder != 0 ? distanceOrder : a.volume.CompareTo(b.volume);
        }

        private static int CompareAdmittedForBlending(AdmittedProbe a, AdmittedProbe b)
            => ReflectionProbePriority.Compare(a.importance, a.volume, b.importance, b.volume);

        // The fade band of a produced cube: a quarter of its smallest half extent, at most 1 m, inside its box.
        private const float ProducedBlendLimit = 1.0f;

        /// <param name="producedCubes">Cubes other modules produced (global illumination's relit captures), admitted with the probes.</param>
        internal void Build(
            ReflectionProbeAtlas atlas,
            SceneTable<InfinityAdditionalReflectionProbeData> probeTable,
            int rasterReflectionCount,
            List<ReflectionCubeSource> producedCubes,
            in CullingResults cullingResults,
            Camera camera,
            int2 screenSize,
            int frame)
        {
            m_Probes.Clear();
            m_Candidates.Clear();
            m_Admitted.Clear();
            m_RasterReflectionCount = math.max(rasterReflectionCount, 0);

            int2 safeScreen = math.max(screenSize, new int2(1, 1));
            float near = camera != null ? camera.nearClipPlane : 0.1f;
            float far = camera != null ? camera.farClipPlane : 1000.0f;
            Vector3 cameraPosition = camera != null ? camera.transform.position : Vector3.zero;
            Matrix4x4 worldToView = camera != null ? camera.worldToCameraMatrix : Matrix4x4.identity;
            Matrix4x4 gpuProjection = camera != null ? GraphicsConventions.GetComputeGpuProjection(camera) : Matrix4x4.identity;
            bool orthographic = camera != null && camera.orthographic;

            m_ClusterIndex.BeginBuild(safeScreen, near, far, ClusterTileSize, ClusterZSlices);

            NativeArray<VisibleReflectionProbe> visible = cullingResults.visibleReflectionProbes;
            if (atlas != null && atlas.Enabled)
            {
                // Stage 1: Distance fade cull, frustum projection, and camera-centric admission ranking so distant
                // tiny probes never starve nearby or enclosing probes when slots are contended.
                for (int i = 0; i < visible.Length; ++i)
                {
                    VisibleReflectionProbe probe = visible[i];
                    ReflectionProbe component = probe.reflectionProbe;
                    Texture texture = probe.texture;
                    if (component == null || texture == null || texture.dimension != TextureDimension.Cube)
                    {
                        continue;
                    }

                    Bounds bounds = probe.bounds;
                    Vector3 center = bounds.center;
                    Vector3 extents = bounds.extents;
                    float blend = math.max(probe.blendDistance, 0.0f);
                    probeTable.TryGet(UnityEntityId.ToUInt64(component), out InfinityAdditionalReflectionProbeData ext);

                    float sqrDistance = bounds.SqrDistance(cameraPosition);
                    float distance = math.sqrt(sqrDistance);
                    float fadeOut = 0.0f;
                    if (ext != null && ext.maxDrawDistance > 0.0f)
                    {
                        float fadeBand = math.max(ext.maxDrawDistanceFade, 1e-4f);
                        fadeOut = 1.0f - math.clamp((ext.maxDrawDistance - distance) / fadeBand, 0.0f, 1.0f);
                        if (fadeOut >= 0.9999f)
                        {
                            continue;
                        }
                    }

                    EReflectionProbeInfluence influence = ext != null ? ext.influence : EReflectionProbeInfluence.Box;
                    bool sphere = influence == EReflectionProbeInfluence.Sphere;
                    bool orientedBox = influence == EReflectionProbeInfluence.OrientedBox;
                    float radius = sphere ? (ext.sphereRadius > 0 ? ext.sphereRadius : math.cmax(new float3(extents.x, extents.y, extents.z))) : 0.0f;

                    Quaternion rotation = orientedBox ? component.transform.rotation : Quaternion.identity;
                    SpatialBounds influenceBounds = sphere
                        ? SpatialVolume.CreateSphere(center, radius + blend).ComputeWorldBounds()
                        : SpatialVolume.CreateBox(center, rotation, extents + Vector3.one * blend).ComputeWorldBounds();
                    if (!SpatialProjection.TryProjectBoundsToTileRect(in influenceBounds, in worldToView, in gpuProjection,
                        orthographic, near, safeScreen, ClusterTileSize, out int4 rect, out float2 depthRange))
                    {
                        continue;
                    }

                    m_Candidates.Add(new ProbeCandidate
                    {
                        visibleIndex = i,
                        producedIndex = -1,
                        containsCamera = sqrDistance <= 0.0f,
                        importance = probe.importance,
                        sqrDistance = sqrDistance,
                        volume = ReflectionProbePriority.Volume(bounds),
                        sphere = sphere,
                        radius = radius,
                        blend = blend,
                        fadeOut = fadeOut,
                        center = center,
                        extents = extents,
                        rotation = rotation,
                        ext = ext,
                        rect = rect,
                        depthRange = depthRange
                    });
                }

                for (int i = 0; i < producedCubes.Count; ++i)
                {
                    ReflectionCubeSource cube = producedCubes[i];
                    var bounds = new Bounds((cube.boxMin + cube.boxMax) * 0.5f, cube.boxMax - cube.boxMin);
                    Vector3 halfExtents = bounds.extents;
                    float blend = Mathf.Min(ProducedBlendLimit, 0.25f * Mathf.Min(halfExtents.x, Mathf.Min(halfExtents.y, halfExtents.z)));
                    SpatialBounds influenceBounds = SpatialVolume.CreateBox(bounds.center, Quaternion.identity, halfExtents).ComputeWorldBounds();
                    if (!SpatialProjection.TryProjectBoundsToTileRect(in influenceBounds, in worldToView, in gpuProjection,
                        orthographic, near, safeScreen, ClusterTileSize, out int4 rect, out float2 depthRange))
                    {
                        continue;
                    }
                    float sqrDistance = bounds.SqrDistance(cameraPosition);
                    m_Candidates.Add(new ProbeCandidate
                    {
                        visibleIndex = -1,
                        producedIndex = i,
                        containsCamera = sqrDistance <= 0.0f,
                        importance = 0,
                        sqrDistance = sqrDistance,
                        volume = ReflectionProbePriority.Volume(bounds),
                        blend = blend,
                        center = bounds.center,
                        extents = halfExtents - Vector3.one * blend,
                        rotation = Quaternion.identity,
                        rect = rect,
                        depthRange = depthRange
                    });
                }

                if (m_Candidates.Count > 1)
                {
                    m_Candidates.Sort(m_AdmissionComparison);
                }

                for (int i = 0; i < m_Candidates.Count && m_Admitted.Count < SpatialProjection.MaxIndexedItems; ++i)
                {
                    ProbeCandidate candidate = m_Candidates[i];
                    if (candidate.visibleIndex < 0)
                    {
                        if (TryAdmitProduced(atlas, producedCubes[candidate.producedIndex], candidate, frame, out AdmittedProbe produced))
                        {
                            m_Admitted.Add(produced);
                        }
                        continue;
                    }
                    VisibleReflectionProbe probe = visible[candidate.visibleIndex];
                    ReflectionProbe component = probe.reflectionProbe;
                    Texture texture = probe.texture;
                    bool realtime = component.mode == ReflectionProbeMode.Realtime;
                    // Static cubemaps deduplicate across probes by texture id (probeId == 0).
                    var key = new ProbeCubeKey(realtime ? UnityEntityId.ToUInt64(component) : 0ul, UnityEntityId.ToUInt64(texture));
                    if (!atlas.Acquire(key, texture, texture.updateCount, realtime, false, frame, out int slot))
                    {
                        continue;
                    }

                    InfinityAdditionalReflectionProbeData ext = candidate.ext;
                    var influence = new ReflectionInfluence
                    {
                        center = candidate.center,
                        rotation = candidate.rotation,
                        extents = candidate.extents,
                        sphere = candidate.sphere,
                        radius = candidate.radius,
                        blendDistance = candidate.blend,
                    };
                    var projection = new ReflectionProjection
                    {
                        proxy = ext != null ? ext.projectionProxy : EReflectionProjectionProxy.Auto,
                        autoProjects = probe.isBoxProjection,
                        boxExtents = ext != null ? ext.projectionBoxExtents : Vector3.one,
                        sphereRadius = ext != null ? ext.projectionSphereRadius : 0.0f,
                        captureWS = ext != null && ext.useCustomCaptureOrigin
                            ? candidate.center + candidate.rotation * ext.captureOriginOffset
                            : component.transform.position,
                    };
                    ReflectionProbeRecord record = ReflectionRecordPack.Build(influence, projection, probe.hdrData.x, slot * 6, atlas.MipCount, candidate.fadeOut);

                    m_Admitted.Add(new AdmittedProbe
                    {
                        importance = candidate.importance,
                        volume = candidate.volume,
                        record = record,
                        rect = candidate.rect,
                        depthRange = candidate.depthRange
                    });
                }

                // Stage 2: Re-sort admitted probes strictly by blending priority (importance DESC, volume ASC)
                // before appending to the GPU cluster index list.
                if (m_Admitted.Count > 1)
                {
                    m_Admitted.Sort(m_BlendComparison);
                }

                for (int i = 0; i < m_Admitted.Count; ++i)
                {
                    AdmittedProbe admitted = m_Admitted[i];
                    m_Probes.Add(admitted.record);
                    m_ClusterIndex.AddItem(admitted.rect, admitted.depthRange);
                }
            }

            m_ClusterIndex.FinalizeBuild();

            if (m_ProbeCapacity < m_Probes.Count)
            {
                int nextCapacity = math.max(m_Probes.Count, m_ProbeCapacity * 2);
                var replacement = new GraphicsBuffer(GraphicsBuffer.Target.Structured, nextCapacity, s_ProbeStride);
                if (m_ProbeBuffer != null)
                {
                    m_RetiredBuffers.Add(m_ProbeBuffer);
                }
                m_ProbeBuffer = replacement;
                m_ProbeCapacity = nextCapacity;
            }
        }

        // A produced cube's atlas slot (filtered again when its version changes) and its record: box influence with the fade
        // band inside, projected onto the whole box from its capture position.
        private static bool TryAdmitProduced(ReflectionProbeAtlas atlas, in ReflectionCubeSource cube, in ProbeCandidate candidate, int frame, out AdmittedProbe admitted)
        {
            admitted = default;
            var key = new ProbeCubeKey(UnityEntityId.ToUInt64(cube.cubeArray), cube.contentId);
            if (!atlas.Acquire(key, cube.cubeArray, cube.version, false, false, frame, out int slot))
            {
                return false;
            }
            var influence = new ReflectionInfluence
            {
                center = candidate.center,
                rotation = Quaternion.identity,
                extents = candidate.extents,
                blendDistance = candidate.blend,
            };
            var projection = new ReflectionProjection
            {
                proxy = EReflectionProjectionProxy.Box,
                autoProjects = true,
                boxExtents = candidate.extents + Vector3.one * candidate.blend,
                captureWS = cube.capturePosition,
            };
            admitted = new AdmittedProbe
            {
                importance = candidate.importance,
                volume = candidate.volume,
                record = ReflectionRecordPack.Build(influence, projection, 1.0f, slot * 6, atlas.MipCount, 0.0f),
                rect = candidate.rect,
                depthRange = candidate.depthRange
            };
            return true;
        }

        internal ReflectionUniform ResolveUniform(bool enabled)
        {
            SpatialClusterGridDesc grid = m_ClusterIndex.Grid;
            return new ReflectionUniform
            {
                clusterParams = grid.clusterParams,
                zSliceParams = grid.zSliceParams,
                probeCount = enabled ? m_Probes.Count : 0
            };
        }

        internal void Upload(in RGTransferEncoder commands)
        {
            commands.SetBufferData(m_ClusterIndex.HeaderBuffer, m_ClusterIndex.Headers);
            commands.SetBufferData(m_ClusterIndex.IndexBuffer, m_ClusterIndex.Indices);
            if (m_Probes.Count > 0)
            {
                if (m_ProbeUpload.Length < m_Probes.Count)
                {
                    m_ProbeUpload = new ReflectionProbeRecord[m_Probes.Count];
                }
                m_Probes.CopyTo(m_ProbeUpload);
                commands.SetBufferData(m_ProbeBuffer, m_ProbeUpload, 0, 0, m_Probes.Count);
            }
        }

        public void Dispose()
        {
            FlushRetiredBuffers();
            m_ProbeBuffer?.Release();
            m_ProbeBuffer = null;
            m_ClusterIndex.Dispose();
        }
    }
}
