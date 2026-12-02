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

    // One reflection probe of the camera's priority-ordered list (higher importance, then smaller volume).
    // GPU-RECORD: ReflectionProbeRecord Shaders/Library/Lighting/ReflectionProbes.hlsl
    [StructLayout(LayoutKind.Sequential)]
    internal struct ReflectionProbeRecord
    {
        // World to influence-box space (rows of a 3x4 affine).
        public Vector4 worldToBox0;
        public Vector4 worldToBox1;
        public Vector4 worldToBox2;
        // xyz = influence half extents including the blend band (sphere: radius in x); w = blend distance.
        public Vector4 extents;
        // xyz = capture position in box space; w = 1 with parallax projection.
        public Vector4 capture;
        // xyz = projection half extents (sphere: radius in x); w = distance fade-out [0..1), 0 = full visibility.
        public Vector4 projection;
        // x = intensity (HDR decode multiplier); y = first atlas slice; z = atlas mip count - 1; w = 1 sphere influence.
        public Vector4 parameters;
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

        static readonly int s_ProbeStride = Marshal.SizeOf<ReflectionProbeRecord>();

        struct ProbeCandidate
        {
            public int visibleIndex;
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

        struct AdmittedProbe
        {
            public int importance;
            public float volume;
            public ReflectionProbeRecord record;
            public int4 rect;
            public float2 depthRange;
        }

        readonly SpatialClusterIndex m_ClusterIndex = new SpatialClusterIndex();
        readonly List<ReflectionProbeRecord> m_Probes = new List<ReflectionProbeRecord>();
        readonly List<ProbeCandidate> m_Candidates = new List<ProbeCandidate>(64);
        readonly List<AdmittedProbe> m_Admitted = new List<AdmittedProbe>(64);
        readonly List<GraphicsBuffer> m_RetiredBuffers = new List<GraphicsBuffer>();
        ReflectionProbeRecord[] m_ProbeUpload = new ReflectionProbeRecord[1];
        GraphicsBuffer m_ProbeBuffer;
        int m_ProbeCapacity;
        int m_RasterReflectionCount;

        readonly Comparison<ProbeCandidate> m_AdmissionComparison;
        readonly Comparison<AdmittedProbe> m_BlendComparison;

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

        static int CompareCandidatesForAdmission(ProbeCandidate a, ProbeCandidate b)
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

        static int CompareAdmittedForBlending(AdmittedProbe a, AdmittedProbe b)
            => ReflectionProbePriority.Compare(a.importance, a.volume, b.importance, b.volume);

        internal void Build(
            ReflectionProbeAtlas atlas,
            SceneTable<InfinityAdditionalReflectionProbeData> probeTable,
            int rasterReflectionCount,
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

                if (m_Candidates.Count > 1)
                {
                    m_Candidates.Sort(m_AdmissionComparison);
                }

                for (int i = 0; i < m_Candidates.Count && m_Admitted.Count < SpatialProjection.MaxIndexedItems; ++i)
                {
                    ProbeCandidate candidate = m_Candidates[i];
                    VisibleReflectionProbe probe = visible[candidate.visibleIndex];
                    ReflectionProbe component = probe.reflectionProbe;
                    Texture texture = probe.texture;
                    bool realtime = component.mode == ReflectionProbeMode.Realtime;
                    // Static cubemaps deduplicate across probes by texture id (probeId == 0).
                    var key = new ProbeCubeKey(realtime ? UnityEntityId.ToUInt64(component) : 0ul, UnityEntityId.ToUInt64(texture));
                    if (!atlas.Acquire(key, texture, texture.updateCount, realtime, frame, out int slot))
                    {
                        continue;
                    }

                    // Orthonormal world-to-box 3x4 affine rows (identity when axis-aligned, R^T when OrientedBox).
                    Matrix4x4 rotMatrix = Matrix4x4.Rotate(Quaternion.Inverse(candidate.rotation));
                    Vector3 row0 = new Vector3(rotMatrix.m00, rotMatrix.m01, rotMatrix.m02);
                    Vector3 row1 = new Vector3(rotMatrix.m10, rotMatrix.m11, rotMatrix.m12);
                    Vector3 row2 = new Vector3(rotMatrix.m20, rotMatrix.m21, rotMatrix.m22);
                    Vector4 worldToBox0 = new Vector4(row0.x, row0.y, row0.z, -Vector3.Dot(row0, candidate.center));
                    Vector4 worldToBox1 = new Vector4(row1.x, row1.y, row1.z, -Vector3.Dot(row1, candidate.center));
                    Vector4 worldToBox2 = new Vector4(row2.x, row2.y, row2.z, -Vector3.Dot(row2, candidate.center));

                    // Projection proxy is independent of influence shape when explicitly configured.
                    float projectionMode;
                    Vector4 projectionVec;
                    InfinityAdditionalReflectionProbeData ext = candidate.ext;
                    EReflectionProjectionProxy proxyMode = ext != null ? ext.projectionProxy : EReflectionProjectionProxy.Auto;
                    if (proxyMode == EReflectionProjectionProxy.None)
                    {
                        projectionMode = 0.0f;
                        projectionVec = new Vector4(0.0f, 0.0f, 0.0f, candidate.fadeOut);
                    }
                    else if (proxyMode == EReflectionProjectionProxy.Box)
                    {
                        projectionMode = 1.0f;
                        Vector3 pe = Vector3.Max(ext.projectionBoxExtents, new Vector3(1e-3f, 1e-3f, 1e-3f));
                        projectionVec = new Vector4(pe.x, pe.y, pe.z, candidate.fadeOut);
                    }
                    else if (proxyMode == EReflectionProjectionProxy.Sphere)
                    {
                        projectionMode = 2.0f;
                        float pr = ext.projectionSphereRadius > 0.0f
                            ? ext.projectionSphereRadius
                            : (candidate.sphere ? candidate.radius : math.cmax(new float3(candidate.extents.x, candidate.extents.y, candidate.extents.z)));
                        projectionVec = new Vector4(pr, 0.0f, 0.0f, candidate.fadeOut);
                    }
                    else
                    {
                        projectionMode = probe.isBoxProjection ? (candidate.sphere ? 2.0f : 1.0f) : 0.0f;
                        projectionVec = candidate.sphere
                            ? new Vector4(candidate.radius, 0.0f, 0.0f, candidate.fadeOut)
                            : new Vector4(candidate.extents.x, candidate.extents.y, candidate.extents.z, candidate.fadeOut);
                    }

                    Vector3 captureWS = ext != null && ext.useCustomCaptureOrigin
                        ? candidate.center + candidate.rotation * ext.captureOriginOffset
                        : component.transform.position;
                    Vector4 capturePos4 = new Vector4(captureWS.x, captureWS.y, captureWS.z, 1.0f);
                    Vector3 captureLocal = new Vector3(
                        Vector4.Dot(worldToBox0, capturePos4),
                        Vector4.Dot(worldToBox1, capturePos4),
                        Vector4.Dot(worldToBox2, capturePos4));

                    var record = new ReflectionProbeRecord
                    {
                        worldToBox0 = worldToBox0,
                        worldToBox1 = worldToBox1,
                        worldToBox2 = worldToBox2,
                        extents = candidate.sphere
                            ? new Vector4(candidate.radius + candidate.blend, 0, 0, candidate.blend)
                            : new Vector4(candidate.extents.x + candidate.blend, candidate.extents.y + candidate.blend, candidate.extents.z + candidate.blend, candidate.blend),
                        capture = new Vector4(captureLocal.x, captureLocal.y, captureLocal.z, projectionMode),
                        projection = projectionVec,
                        parameters = new Vector4(probe.hdrData.x, slot * 6, atlas.MipCount - 1, candidate.sphere ? 1 : 0),
                    };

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
