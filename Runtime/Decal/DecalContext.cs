using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;
using InfinityTech.Component;
using InfinityTech.Core;
using InfinityTech.Rendering.RenderGraph;
using InfinityTech.Rendering.Spatial;

namespace InfinityTech.Rendering.Decal
{
    internal static class DecalShaderIDs
    {
        public static readonly int DecalRecords = Shader.PropertyToID("SRV_DecalRecords");
        public static readonly int DecalClusterHeaders = Shader.PropertyToID("SRV_DecalClusterHeaders");
        public static readonly int DecalClusterIndices = Shader.PropertyToID("SRV_DecalClusterIndices");

        public static readonly RGResourceKey DecalRecordBuffer = new RGResourceKey("_DecalRecordBuffer");
        public static readonly RGResourceKey DecalClusterHeaderBuffer = new RGResourceKey("_DecalClusterHeaderBuffer");
        public static readonly RGResourceKey DecalClusterIndexBuffer = new RGResourceKey("_DecalClusterIndexBuffer");
        // The texture arrays of the clustered decal maps in the camera graph, by EDecalTextureChannel.
        public static readonly RGResourceKey[] DecalTextureArrays =
        {
            new RGResourceKey("_DecalBaseColorArray"),
            new RGResourceKey("_DecalNormalArray"),
            new RGResourceKey("_DecalMaskArray"),
        };
    }

    // The properties of InfinityPipeline/Decal (Shaders/Surface/Decal.shader): the drawn passes read them on the GPU,
    // DecalContext reads them into clustered decal records, DecalTargetUtility reads the target.
    internal static class DecalMaterialShaderIDs
    {
        public static readonly int BaseMap = Shader.PropertyToID("_BaseMap");
        public static readonly int BaseColor = Shader.PropertyToID("_BaseColor");
        public static readonly int NormalMap = Shader.PropertyToID("_NormalMap");
        public static readonly int NormalScale = Shader.PropertyToID("_NormalScale");
        public static readonly int MaskMap = Shader.PropertyToID("_MaskMap");
        public static readonly int Roughness = Shader.PropertyToID("_Roughness");
        public static readonly int Metallic = Shader.PropertyToID("_Metallic");
        public static readonly int SpecularLevel = Shader.PropertyToID("_SpecularLevel");
        public static readonly int AffectBaseColor = Shader.PropertyToID("_AffectBaseColor");
        public static readonly int AffectNormal = Shader.PropertyToID("_AffectNormal");
        public static readonly int AffectMaterial = Shader.PropertyToID("_AffectMaterial");
        public static readonly int DecalTarget = Shader.PropertyToID("_DecalTarget");
        public static readonly int DecalReplaceNormal = Shader.PropertyToID("_DecalReplaceNormal");
        public static readonly int DecalReplaceMaskA = Shader.PropertyToID("_DecalReplaceMaskA");
        public static readonly int DecalReplaceMaskB = Shader.PropertyToID("_DecalReplaceMaskB");
    }

    // One clustered decal (DecalContext.BuildRecord), in drawOrder ascending priority.
    // GPU-RECORD: DecalRecord Shaders/Library/DecalCluster.hlsl
    [StructLayout(LayoutKind.Sequential)]
    internal struct DecalRecord
    {
        // World to decal box rows; normalized xyz are the projector's right, up and forward axes.
        public Vector4 worldToBox0;
        public Vector4 worldToBox1;
        public Vector4 worldToBox2;
        // Linear base color; w = opacity.
        public Vector4 baseColor;
        // x = roughness, y = metallic, z = specular level, w = normal scale.
        public Vector4 materialParams;
        // DecalComponent.AngleFadeParameters.
        public Vector4 angleFade;
        // xy = uv scale, zw = uv bias.
        public Vector4 uvScaleBias;
        // Base color, normal and mask slices in DecalTextureArray; -1 without a map.
        public Vector4 mapSlices;
        // x = rendering layer mask, y = affect mask (Shaders/Library/Material/DecalLook.hlsl DECAL_AFFECT_*).
        public Vector4 layerAndAffect;
    }

    // The look a clustered decal takes from its InfinityPipeline/Decal material, read once per material per camera.
    internal struct ClusteredDecalLook
    {
        public Vector4 baseColor;
        public Vector4 materialParams;
        public Vector4 mapSlices;
        public float affectMask;
        // Every assigned map has a texture array slice; a decal without one draws nothing this frame.
        public bool admitted;
    }

    // Camera-constant decal cluster parameters uploaded once before the camera graph.
    // GPU-RECORD: DecalUniform Shaders/Library/DecalCluster.hlsl
    [StructLayout(LayoutKind.Sequential)]
    internal struct DecalUniform
    {
        public Vector4 clusterParams;
        public Vector4 zSliceParams;
        public int decalCount;
        public int padding0;
        public int padding1;
        public int padding2;
    }

    /// <summary>
    /// Per-camera view layer across all decal paths (DBuffer, DirectGBuffer, Clustered): tallies raster decal counts and
    /// builds a drawOrder-preserving 3D cluster index for clustered decals with zero steady-state allocations. A clustered
    /// decal's look comes from its renderer's InfinityPipeline/Decal material, read once per material per camera; its maps
    /// take slices of the DecalTextureArray. A material without the decal properties is an error (R8); a decal whose maps
    /// find no slice draws nothing this frame, and the Editor warns once per run of such frames.
    /// </summary>
    internal sealed class DecalContext : IDisposable
    {
        public const int ClusterTileSize = 64;
        public const int ClusterZSlices = 16;

        private static readonly int s_RecordStride = Marshal.SizeOf<DecalRecord>();
        // The properties a clustered decal material must declare, with their names for the error.
        private static readonly int[] s_LookPropertyIDs =
        {
            DecalMaterialShaderIDs.BaseMap, DecalMaterialShaderIDs.BaseColor, DecalMaterialShaderIDs.NormalMap, DecalMaterialShaderIDs.NormalScale,
            DecalMaterialShaderIDs.MaskMap, DecalMaterialShaderIDs.Roughness, DecalMaterialShaderIDs.Metallic, DecalMaterialShaderIDs.SpecularLevel,
            DecalMaterialShaderIDs.AffectBaseColor, DecalMaterialShaderIDs.AffectNormal, DecalMaterialShaderIDs.AffectMaterial,
        };
        private static readonly string[] s_LookPropertyNames =
        {
            "_BaseMap", "_BaseColor", "_NormalMap", "_NormalScale", "_MaskMap", "_Roughness", "_Metallic", "_SpecularLevel",
            "_AffectBaseColor", "_AffectNormal", "_AffectMaterial",
        };

        private struct ClusteredCandidate
        {
            public DecalComponent component;
            public Material material;
            public int drawOrder;
            public int4 tileRect;
            public float2 depthRange;
        }

        private static readonly Comparison<ClusteredCandidate> s_ByDrawOrder = (a, b) => a.drawOrder.CompareTo(b.drawOrder);

        private readonly SpatialClusterIndex m_ClusterIndex = new SpatialClusterIndex();
        private readonly List<ClusteredCandidate> m_Candidates = new List<ClusteredCandidate>();
        private readonly List<DecalRecord> m_Records = new List<DecalRecord>();
        private readonly Dictionary<ulong, ClusteredDecalLook> m_Looks = new Dictionary<ulong, ClusteredDecalLook>();
        private readonly List<GraphicsBuffer> m_RetiredBuffers = new List<GraphicsBuffer>();
        private DecalRecord[] m_Upload = new DecalRecord[1];
        private GraphicsBuffer m_RecordBuffer;
        private int m_RecordCapacity;
        private int m_DBufferCount;
        private int m_DirectCount;
        private int m_DirectNormalCount;
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
        private int m_LastRejectionFrame = int.MinValue;
#endif

        internal DecalContext()
        {
            m_RecordCapacity = 1;
            m_RecordBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, m_RecordCapacity, s_RecordStride);
        }

        internal int DBufferDecalCount => m_DBufferCount;
        internal int DirectDecalCount => m_DirectCount;
        internal int DirectNormalDecalCount => m_DirectNormalCount;
        internal int ClusteredDecalCount => m_Records.Count;
        internal int TotalDecalCount => m_DBufferCount + m_DirectCount + m_Records.Count;
        internal GraphicsBuffer RecordBuffer => m_RecordBuffer;
        internal GraphicsBuffer ClusterHeaderBuffer => m_ClusterIndex.HeaderBuffer;
        internal GraphicsBuffer ClusterIndexBuffer => m_ClusterIndex.IndexBuffer;

        internal void FlushRetiredBuffers()
        {
            for (int i = 0; i < m_RetiredBuffers.Count; ++i)
            {
                m_RetiredBuffers[i].Release();
            }
            m_RetiredBuffers.Clear();
            m_ClusterIndex.FlushRetired();
        }

        internal void Build(SceneTable<DecalComponent> decalTable, DecalTextureArray textures, Camera camera, int2 screenSize, int frame)
        {
            m_Candidates.Clear();
            m_Records.Clear();
            m_Looks.Clear();
            m_DBufferCount = 0;
            m_DirectCount = 0;
            m_DirectNormalCount = 0;

            int2 safeScreen = math.max(screenSize, new int2(1, 1));
            float near = camera != null ? camera.nearClipPlane : 0.1f;
            float far = camera != null ? camera.farClipPlane : 1000.0f;
            Matrix4x4 worldToView = camera != null ? camera.worldToCameraMatrix : Matrix4x4.identity;
            Matrix4x4 gpuProjection = camera != null ? GraphicsConventions.GetComputeGpuProjection(camera) : Matrix4x4.identity;
            bool orthographic = camera != null && camera.orthographic;

            m_ClusterIndex.BeginBuild(safeScreen, near, far, ClusterTileSize, ClusterZSlices);

            foreach (DecalComponent decal in decalTable.components)
            {
                if (decal == null || !decal.isActiveAndEnabled)
                {
                    continue;
                }
                Material material = decal.DecalRenderer.sharedMaterial;
                if (material == null)
                {
                    throw new InvalidOperationException($"Decal '{decal.name}' has no material.");
                }

                if (decal.executionMode != EDecalExecutionMode.Clustered)
                {
                    if (DecalTargetUtility.Read(material) == EDecalTarget.DBuffer)
                    {
                        m_DBufferCount++;
                    }
                    else
                    {
                        m_DirectCount++;
                        if (DecalTargetUtility.ClipReplaces(material))
                        {
                            m_DirectNormalCount++;
                        }
                    }
                    continue;
                }

                Transform t = decal.transform;
                Vector3 halfExtents = new Vector3(
                    math.max(math.abs(t.lossyScale.x) * 0.5f, 1e-4f),
                    math.max(math.abs(t.lossyScale.y) * 0.5f, 1e-4f),
                    math.max(math.abs(t.lossyScale.z) * 0.5f, 1e-4f));
                SpatialBounds bounds = SpatialVolume.CreateBox(t.position, t.rotation, halfExtents).ComputeWorldBounds();
                if (!SpatialProjection.TryProjectBoundsToTileRect(in bounds, in worldToView, in gpuProjection,
                    orthographic, near, safeScreen, ClusterTileSize, out int4 tileRect, out float2 depthRange))
                {
                    continue;
                }

                m_Candidates.Add(new ClusteredCandidate
                {
                    component = decal,
                    material = material,
                    drawOrder = decal.drawOrder,
                    tileRect = tileRect,
                    depthRange = depthRange
                });
            }

            if (m_Candidates.Count > 1)
            {
                m_Candidates.Sort(s_ByDrawOrder);
            }

            int rejected = 0;
            int count = math.min(m_Candidates.Count, SpatialProjection.MaxIndexedItems);
            for (int i = 0; i < count; ++i)
            {
                ClusteredCandidate candidate = m_Candidates[i];
                ulong materialId = UnityEntityId.ToUInt64(candidate.material);
                if (!m_Looks.TryGetValue(materialId, out ClusteredDecalLook look))
                {
                    look = ReadLook(candidate.material, textures, frame);
                    m_Looks.Add(materialId, look);
                }
                if (!look.admitted)
                {
                    rejected++;
                    continue;
                }
                m_Records.Add(BuildRecord(candidate.component, look));
                m_ClusterIndex.AddItem(candidate.tileRect, candidate.depthRange);
            }
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
            ReportRejections(rejected, frame);
#endif

            m_ClusterIndex.FinalizeBuild();

            if (m_RecordCapacity < m_Records.Count)
            {
                int nextCapacity = math.max(m_Records.Count, m_RecordCapacity * 2);
                var replacement = new GraphicsBuffer(GraphicsBuffer.Target.Structured, nextCapacity, s_RecordStride);
                if (m_RecordBuffer != null)
                {
                    m_RetiredBuffers.Add(m_RecordBuffer);
                }
                m_RecordBuffer = replacement;
                m_RecordCapacity = nextCapacity;
            }
        }

        // The look of a clustered decal material: its constants, and a texture array slice for each assigned map (queuing
        // the copy of a map that is new or changed). A material without the InfinityPipeline/Decal properties is an error.
        internal static ClusteredDecalLook ReadLook(Material material, DecalTextureArray textures, int frame)
        {
            string missing = MissingLookProperty(material);
            if (missing != null)
            {
                throw new InvalidOperationException($"Material '{material.name}' ({material.shader.name}) has no {missing}: "
                    + "a clustered decal takes its look from an InfinityPipeline/Decal material.");
            }
            Color baseColor = material.GetColor(DecalMaterialShaderIDs.BaseColor).linear;
            var look = new ClusteredDecalLook
            {
                baseColor = new Vector4(baseColor.r, baseColor.g, baseColor.b, baseColor.a),
                materialParams = new Vector4(material.GetFloat(DecalMaterialShaderIDs.Roughness), material.GetFloat(DecalMaterialShaderIDs.Metallic),
                    material.GetFloat(DecalMaterialShaderIDs.SpecularLevel), material.GetFloat(DecalMaterialShaderIDs.NormalScale)),
                affectMask = (material.GetFloat(DecalMaterialShaderIDs.AffectBaseColor) > 0.5f ? 1 : 0)
                    | (material.GetFloat(DecalMaterialShaderIDs.AffectNormal) > 0.5f ? 2 : 0)
                    | (material.GetFloat(DecalMaterialShaderIDs.AffectMaterial) > 0.5f ? 4 : 0),
                admitted = true,
            };
            look.mapSlices = new Vector4(
                MapSlice(material.GetTexture(DecalMaterialShaderIDs.BaseMap), EDecalTextureChannel.BaseColor, textures, frame, ref look.admitted),
                MapSlice(material.GetTexture(DecalMaterialShaderIDs.NormalMap), EDecalTextureChannel.Normal, textures, frame, ref look.admitted),
                MapSlice(material.GetTexture(DecalMaterialShaderIDs.MaskMap), EDecalTextureChannel.Mask, textures, frame, ref look.admitted),
                0.0f);
            return look;
        }

        // The first property of the clustered decal look the material does not declare, or null.
        internal static string MissingLookProperty(Material material)
        {
            for (int i = 0; i < s_LookPropertyIDs.Length; ++i)
            {
                if (!material.HasProperty(s_LookPropertyIDs[i]))
                {
                    return s_LookPropertyNames[i];
                }
            }
            return null;
        }

        private static float MapSlice(Texture map, EDecalTextureChannel channel, DecalTextureArray textures, int frame, ref bool admitted)
        {
            if (map == null)
            {
                return -1.0f;
            }
            if (textures.Acquire(channel, map, frame, out int slice))
            {
                return slice;
            }
            admitted = false;
            return -1.0f;
        }

        // The record of a clustered decal: its box and projector from the component, its look from the material.
        internal static DecalRecord BuildRecord(DecalComponent decal, in ClusteredDecalLook look)
        {
            Matrix4x4 worldToBox = decal.transform.worldToLocalMatrix;
            // All-zero scale means identity, as DecalProjectedUV reads an unset property block.
            Vector2 uvScale = decal.uvScale == Vector2.zero ? Vector2.one : decal.uvScale;
            return new DecalRecord
            {
                worldToBox0 = worldToBox.GetRow(0),
                worldToBox1 = worldToBox.GetRow(1),
                worldToBox2 = worldToBox.GetRow(2),
                baseColor = look.baseColor,
                materialParams = look.materialParams,
                angleFade = DecalComponent.AngleFadeParameters(decal.startAngleFade, decal.endAngleFade),
                uvScaleBias = new Vector4(uvScale.x, uvScale.y, decal.uvBias.x, decal.uvBias.y),
                mapSlices = look.mapSlices,
                layerAndAffect = new Vector4(RenderingLayerUtility.Validate((uint)decal.renderingLayerMask), look.affectMask, 0.0f, 0.0f)
            };
        }

#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
        // Once per run of frames with rejections: their decals draw nothing until slots free.
        private void ReportRejections(int rejected, int frame)
        {
            if (rejected == 0)
            {
                return;
            }
            if (m_LastRejectionFrame < frame - 1)
            {
                Debug.LogWarning($"InfinityRP: {rejected} clustered decal(s) draw nothing: their maps found no slot in the decal texture arrays "
                    + "(Map Resolution is 0, or every slot is in use this frame). Raise Map Slots (Decal > Clustered Decal Maps) on the pipeline asset.");
            }
            m_LastRejectionFrame = frame;
        }
#endif

        internal DecalUniform ResolveUniform(bool enabled)
        {
            SpatialClusterGridDesc grid = m_ClusterIndex.Grid;
            return new DecalUniform
            {
                clusterParams = grid.clusterParams,
                zSliceParams = grid.zSliceParams,
                decalCount = enabled ? m_Records.Count : 0
            };
        }

        internal void Upload(in RGTransferEncoder commands)
        {
            commands.SetBufferData(m_ClusterIndex.HeaderBuffer, m_ClusterIndex.Headers);
            commands.SetBufferData(m_ClusterIndex.IndexBuffer, m_ClusterIndex.Indices);
            if (m_Records.Count > 0)
            {
                if (m_Upload.Length < m_Records.Count)
                {
                    m_Upload = new DecalRecord[m_Records.Count];
                }
                m_Records.CopyTo(m_Upload);
                commands.SetBufferData(m_RecordBuffer, m_Upload, 0, 0, m_Records.Count);
            }
        }

        public void Dispose()
        {
            FlushRetiredBuffers();
            m_RecordBuffer?.Release();
            m_RecordBuffer = null;
            m_ClusterIndex.Dispose();
        }
    }
}
