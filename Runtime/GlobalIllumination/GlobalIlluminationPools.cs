using System;
using System.Linq;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using Unity.Collections.LowLevel.Unsafe;
using InfinityTech.Rendering.GPUResource;

namespace InfinityTech.Rendering.GlobalIllumination
{
    public enum EGlobalIlluminationBuffer
    {
        Pages, Index, Bricks, Sources, Dependencies, Surfels, Runs, Seams, Lights, SeamValues, ReflectionBindings, CellRanges, SurfelRuntime, SurfelClusters, CellWalls,
        // Upload streams, grown to the next power of two of their use.
        UploadPairs, UploadWords, UploadQuads, UploadSurfelQuads, UploadVisibilityQuads, UploadBrickSlots, WorkRelightChunks, WorkBricks, WorkSeams, VisibilityWork,
        ShadowWork, ShadowViews, CapturePoints, ReflectionWork, TransportWork, TransportStatics, SweepWork, WorkClusters,
    }

    public enum EGlobalIlluminationTexture
    {
        // The probe radiance moments: one texture per color channel, (L0, L1x, L1y, L1z) of that channel (ProbeCoefficientEncoding).
        PageTable, ProbeRadianceRed, ProbeRadianceGreen, ProbeRadianceBlue, ProbeStatic, ProbeDepth, SurfelIncoming, SurfelAlbedo, SurfelEmissive, VisibilityCache,
    }

    /// <summary>
    /// The persistent GPU resources of the global illumination field, sized by the directory's capacity (never above the
    /// profile's) and owned through one history cache (its frame transaction retires replaced resources after the reuse
    /// fence). A texture created again lost its content: <see cref="AcquireTexture"/> reports it and the module reseeds from
    /// cooked data; a new capacity creates every resource again.
    /// </summary>
    internal sealed class GlobalIlluminationPools : IFrameTransaction, IDisposable
    {
        // History IDs in enum order.
        private static readonly int[] s_BufferIDs =
        {
            Shader.PropertyToID("GlobalIlluminationBufferPages"),
            Shader.PropertyToID("GlobalIlluminationBufferIndex"),
            Shader.PropertyToID("GlobalIlluminationBufferBricks"),
            Shader.PropertyToID("GlobalIlluminationBufferSources"),
            Shader.PropertyToID("GlobalIlluminationBufferDependencies"),
            Shader.PropertyToID("GlobalIlluminationBufferSurfels"),
            Shader.PropertyToID("GlobalIlluminationBufferRuns"),
            Shader.PropertyToID("GlobalIlluminationBufferSeams"),
            Shader.PropertyToID("GlobalIlluminationBufferLights"),
            Shader.PropertyToID("GlobalIlluminationBufferSeamValues"),
            Shader.PropertyToID("GlobalIlluminationBufferReflectionBindings"),
            Shader.PropertyToID("GlobalIlluminationBufferCellRanges"),
            Shader.PropertyToID("GlobalIlluminationBufferSurfelRuntime"),
            Shader.PropertyToID("GlobalIlluminationBufferSurfelClusters"),
            Shader.PropertyToID("GlobalIlluminationBufferCellWalls"),
            Shader.PropertyToID("GlobalIlluminationBufferUploadPairs"),
            Shader.PropertyToID("GlobalIlluminationBufferUploadWords"),
            Shader.PropertyToID("GlobalIlluminationBufferUploadQuads"),
            Shader.PropertyToID("GlobalIlluminationBufferUploadSurfelQuads"),
            Shader.PropertyToID("GlobalIlluminationBufferUploadVisibilityQuads"),
            Shader.PropertyToID("GlobalIlluminationBufferUploadBrickSlots"),
            Shader.PropertyToID("GlobalIlluminationBufferWorkRelightChunks"),
            Shader.PropertyToID("GlobalIlluminationBufferWorkBricks"),
            Shader.PropertyToID("GlobalIlluminationBufferWorkSeams"),
            Shader.PropertyToID("GlobalIlluminationBufferVisibilityWork"),
            Shader.PropertyToID("GlobalIlluminationBufferShadowWork"),
            Shader.PropertyToID("GlobalIlluminationBufferShadowViews"),
            Shader.PropertyToID("GlobalIlluminationBufferCapturePoints"),
            Shader.PropertyToID("GlobalIlluminationBufferReflectionWork"),
            Shader.PropertyToID("GlobalIlluminationBufferTransportWork"),
            Shader.PropertyToID("GlobalIlluminationBufferTransportStatics"),
            Shader.PropertyToID("GlobalIlluminationBufferSweepWork"),
            Shader.PropertyToID("GlobalIlluminationBufferWorkClusters"),
        };
        private static readonly int[] s_TextureIDs =
        {
            Shader.PropertyToID("GlobalIlluminationTexturePageTable"),
            Shader.PropertyToID("GlobalIlluminationTextureProbeRadianceRed"),
            Shader.PropertyToID("GlobalIlluminationTextureProbeRadianceGreen"),
            Shader.PropertyToID("GlobalIlluminationTextureProbeRadianceBlue"),
            Shader.PropertyToID("GlobalIlluminationTextureProbeStatic"),
            Shader.PropertyToID("GlobalIlluminationTextureProbeDepth"),
            Shader.PropertyToID("GlobalIlluminationTextureSurfelIncoming"),
            Shader.PropertyToID("GlobalIlluminationTextureSurfelAlbedo"),
            Shader.PropertyToID("GlobalIlluminationTextureSurfelEmissive"),
            Shader.PropertyToID("GlobalIlluminationTextureVisibilityCache"),
        };

        // One relit cube per reflection slot (AcquireReflection).
        private static readonly int[] s_ReflectionIDs = Enumerable.Range(0, GlobalIlluminationCapacity.MaxResidentReflections)
            .Select(slot => Shader.PropertyToID("GlobalIlluminationTextureReflection" + slot)).ToArray();

        // Resource names in enum order, resolved once (a per-acquire ToString would allocate at frame rate).
        private static readonly string[] s_BufferNames = Enum.GetNames(typeof(EGlobalIlluminationBuffer));
        private static readonly string[] s_TextureNames = Enum.GetNames(typeof(EGlobalIlluminationTexture));

        private readonly HistoryCache m_History;
        private readonly GlobalIlluminationProfile m_Profile;
        // The runtime transport producer runs: the runtime slot table and the cell ranges hold every resident page's.
        private readonly bool m_RuntimeTransport;
        private GlobalIlluminationCapacity m_Capacity;

        public GlobalIlluminationPools(ResourcePool pool, in GlobalIlluminationProfile profile, in GlobalIlluminationCapacity capacity, bool runtimeTransport)
        {
            m_History = new HistoryCache(pool);
            m_Profile = profile;
            m_Capacity = capacity;
            m_RuntimeTransport = runtimeTransport;
        }

        public GlobalIlluminationCapacity capacity => m_Capacity;

        /// <summary>
        /// Sizes every resource for a new capacity: the current ones retire (they return after the reuse fence) and each is
        /// created again at its next acquire, which reports the textures created, so the module reseeds. Between frames.
        /// </summary>
        public void SetCapacity(in GlobalIlluminationCapacity capacity)
        {
            if (capacity.Equals(m_Capacity))
            {
                return;
            }
            m_Capacity = capacity;
            m_History.RetireAll();
        }

        /// <summary>
        /// The formats of the field and the usage each needs on every graphics API. Null when all are supported, else the
        /// first missing one.
        /// </summary>
        public static string ResolveUnsupportedFormat()
        {
            GraphicsFormat[] formats =
            {
                GraphicsFormat.R16G16B16A16_SFloat, GraphicsFormat.R8G8B8A8_UNorm, GraphicsFormat.R8G8B8A8_SNorm,
                GraphicsFormat.R8G8_UNorm, GraphicsFormat.R8_UNorm,
            };
            foreach (GraphicsFormat format in formats)
            {
                if (!SystemInfo.IsFormatSupported(format, GraphicsFormatUsage.LoadStore | GraphicsFormatUsage.Sample))
                {
                    return format.ToString();
                }
            }
            // Match the pipeline's Scene Color capability: Unity can report Sample false for B10G11R11 even when it samples.
            const GraphicsFormat hdr = GraphicsFormat.B10G11R11_UFloatPack32;
            if (!SystemInfo.IsFormatSupported(hdr, GraphicsFormatUsage.Render | GraphicsFormatUsage.LoadStore))
            {
                return hdr.ToString();
            }
            // Page-table reads use integer Load, not a texture sampler.
            const GraphicsFormat pageTable = GraphicsFormat.R32_UInt;
            if (!SystemInfo.IsFormatSupported(pageTable, GraphicsFormatUsage.LoadStore))
            {
                return pageTable.ToString();
            }
            return null;
        }

        public BufferHandle AcquireBuffer(EGlobalIlluminationBuffer buffer)
        {
            int transport = m_Capacity.transportPages;
            int indexCells = m_Profile.indexResolution * m_Profile.indexResolution * m_Profile.indexResolution;
            BufferDescriptor descriptor = buffer switch
            {
                EGlobalIlluminationBuffer.Pages => new BufferDescriptor(transport, UnsafeUtility.SizeOf<ProbePageRecord>()),
                EGlobalIlluminationBuffer.Index => new BufferDescriptor(transport * indexCells, 4),
                EGlobalIlluminationBuffer.Bricks => new BufferDescriptor(m_Capacity.atlasBrickCount, 16),
                EGlobalIlluminationBuffer.Sources => new BufferDescriptor(m_Capacity.atlasBrickCount * BrickLayout.ProbesPerBrick * m_Profile.sourcesPerProbe, 8),
                EGlobalIlluminationBuffer.Dependencies => new BufferDescriptor(transport * (PayloadFormat.MaxDependencies + 1), 4),
                EGlobalIlluminationBuffer.Surfels => new BufferDescriptor(m_Capacity.surfels, 40),
                EGlobalIlluminationBuffer.Runs => new BufferDescriptor(transport * VisibilityRunTable.MaxRunsPerPage, 16),
                EGlobalIlluminationBuffer.Seams => new BufferDescriptor(Math.Max(1, m_Capacity.seams), 8),
                // Parallel to the surfels: a surfel's or a cluster's record.
                EGlobalIlluminationBuffer.SurfelClusters => new BufferDescriptor(m_Capacity.surfels, 12),
                EGlobalIlluminationBuffer.CellWalls => new BufferDescriptor(m_Capacity.atlasBrickCount * BrickLayout.CellsPerBrick, 32),
                // Every resident capture slot owns 6 faces of bindings at the profile's capture resolution.
                // Without the runtime transport producer no source names a runtime surfel: one unread element each.
                EGlobalIlluminationBuffer.CellRanges => new BufferDescriptor(m_RuntimeTransport ? transport * indexCells : 1, 4),
                EGlobalIlluminationBuffer.SurfelRuntime => new BufferDescriptor(m_RuntimeTransport ? m_Capacity.surfels : 1, 8),
                EGlobalIlluminationBuffer.ReflectionBindings => new BufferDescriptor(
                    GlobalIlluminationCapacity.MaxResidentReflections * 6 * m_Profile.reflectionResolution * m_Profile.reflectionResolution, 8),
                _ => throw new ArgumentOutOfRangeException(nameof(buffer), buffer, "Not a fixed global illumination buffer."),
            };
            descriptor.name = s_BufferNames[(int)buffer];
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
            if (IsMutable(buffer))
            {
                descriptor.target |= GraphicsBuffer.Target.CopySource;
                if (m_Replay)
                {
                    descriptor.target |= GraphicsBuffer.Target.CopyDestination;
                    return m_History.GetWriteBuffer(s_BufferIDs[(int)buffer], descriptor);
                }
            }
#endif
            return m_History.GetBuffer(s_BufferIDs[(int)buffer], descriptor);
        }

        /// <summary>A buffer whose size follows its use (upload streams, work lists, lights): grown to a power of two.</summary>
        public BufferHandle AcquireBuffer(EGlobalIlluminationBuffer buffer, int count, int stride)
        {
            var descriptor = new BufferDescriptor(Mathf.NextPowerOfTwo(Math.Max(64, count)), stride) { name = s_BufferNames[(int)buffer] };
            return m_History.GetBuffer(s_BufferIDs[(int)buffer], descriptor);
        }

        public TextureHandle AcquireTexture(EGlobalIlluminationTexture texture, out bool created)
        {
            int atlasX = m_Capacity.atlasBricksX * BrickLayout.ProbesPerAxis;
            int atlasY = m_Capacity.atlasBricksY * BrickLayout.ProbesPerAxis;
            int atlasZ = m_Capacity.atlasBricksZ * BrickLayout.ProbesPerAxis;
            int surfelRows = m_Capacity.surfels / GlobalIlluminationProfile.SurfelStateWidth;
            int probeRows = (m_Capacity.atlasBrickCount * BrickLayout.ProbesPerBrick + 1023) / 1024;
            TextureDescriptor descriptor = texture switch
            {
                EGlobalIlluminationTexture.PageTable => Volume(PageAddress.TableSizeX, PageAddress.TableSizeY, PageAddress.TableSizeZ, GraphicsFormat.R32_UInt, FilterMode.Point),
                EGlobalIlluminationTexture.ProbeRadianceRed or EGlobalIlluminationTexture.ProbeRadianceGreen or EGlobalIlluminationTexture.ProbeRadianceBlue
                    => Volume(atlasX, atlasY, atlasZ, GraphicsFormat.R16G16B16A16_SFloat, FilterMode.Bilinear),
                EGlobalIlluminationTexture.ProbeStatic => Volume(atlasX, atlasY, atlasZ, GraphicsFormat.R8G8B8A8_SNorm, FilterMode.Point),
                // Two hit distance moments per texel (EPayloadSection.ProbeDepth).
                EGlobalIlluminationTexture.ProbeDepth => Plane(4096, probeRows * 4, GraphicsFormat.R8G8_UNorm),
                EGlobalIlluminationTexture.SurfelIncoming or EGlobalIlluminationTexture.SurfelEmissive
                    => Plane(GlobalIlluminationProfile.SurfelStateWidth, surfelRows, GraphicsFormat.B10G11R11_UFloatPack32),
                EGlobalIlluminationTexture.SurfelAlbedo => Plane(GlobalIlluminationProfile.SurfelStateWidth, surfelRows, GraphicsFormat.R8G8B8A8_UNorm),
                EGlobalIlluminationTexture.VisibilityCache => Plane(GlobalIlluminationProfile.SurfelStateWidth, m_Capacity.visibilityValues / GlobalIlluminationProfile.SurfelStateWidth, GraphicsFormat.R8_UNorm),
                _ => throw new ArgumentOutOfRangeException(nameof(texture), texture, "Unknown global illumination texture."),
            };
            descriptor.name = s_TextureNames[(int)texture];
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
            if (m_Replay)
            {
                created = false;
                return m_History.GetWriteTexture(s_TextureIDs[(int)texture], descriptor);
            }
#endif
            return m_History.GetTexture(s_TextureIDs[(int)texture], descriptor, out created);
        }

        /// <summary>
        /// The relit, unfiltered cube of a reflection slot: 6 slices of the profile's capture resolution in CubemapFaceDirection
        /// layout, HDR radiance without mips. The reflection atlas filters it (ReflectionContext).
        /// </summary>
        public TextureHandle AcquireReflection(int slot, out bool created)
        {
            int resolution = m_Profile.reflectionResolution;
            var descriptor = new TextureDescriptor(resolution, resolution, 6)
            {
                name = "GlobalIlluminationReflection",
                dimension = TextureDimension.Tex2DArray,
                colorFormat = GraphicsFormat.B10G11R11_UFloatPack32,
                depthStencilFormat = GraphicsFormat.None,
                enableRandomWrite = true,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
            };
            return m_History.GetTexture(s_ReflectionIDs[slot], descriptor, out created);
        }

        private static TextureDescriptor Volume(int width, int height, int depth, GraphicsFormat format, FilterMode filter) => new TextureDescriptor(width, height, depth)
        {
            dimension = TextureDimension.Tex3D,
            colorFormat = format,
            depthStencilFormat = GraphicsFormat.None,
            enableRandomWrite = true,
            filterMode = filter,
            wrapMode = TextureWrapMode.Clamp,
        };

        private static TextureDescriptor Plane(int width, int height, GraphicsFormat format) => new TextureDescriptor(width, Math.Max(1, height))
        {
            dimension = TextureDimension.Tex2D,
            colorFormat = format,
            depthStencilFormat = GraphicsFormat.None,
            enableRandomWrite = true,
            filterMode = FilterMode.Point,
            wrapMode = TextureWrapMode.Clamp,
        };

#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
        private bool m_Replay;
        private bool m_HasReplayStorage;

        // Upload streams and tables are rebuilt before use. Runtime transport also mutates sources and surfels.
        private bool IsMutable(EGlobalIlluminationBuffer buffer)
            => buffer == EGlobalIlluminationBuffer.SurfelClusters
                || (m_RuntimeTransport && buffer is EGlobalIlluminationBuffer.SurfelRuntime
                    or EGlobalIlluminationBuffer.Surfels or EGlobalIlluminationBuffer.Sources);

        // Seed the pending side before importing it into either graph. The next redraw reads the same baseline.
        internal void PrepareReplay(CommandBuffer commands)
        {
            m_HasReplayStorage = true;
            for (int index = 0; index < s_TextureIDs.Length; ++index)
            {
                TextureHandle sourceHandle = AcquireTexture((EGlobalIlluminationTexture)index, out _);
                TextureHandle targetHandle = m_History.GetWriteTexture(s_TextureIDs[index], sourceHandle.descriptor);
                commands.CopyTexture(sourceHandle.texture.rt, targetHandle.texture.rt);
            }
            for (int index = 0; index < s_BufferIDs.Length; ++index)
            {
                var buffer = (EGlobalIlluminationBuffer)index;
                if (!IsMutable(buffer)) continue;
                BufferHandle sourceHandle = AcquireBuffer(buffer);
                BufferDescriptor descriptor = sourceHandle.descriptor;
                descriptor.target |= GraphicsBuffer.Target.CopyDestination;
                BufferHandle targetHandle = m_History.GetWriteBuffer(s_BufferIDs[index], descriptor);
                commands.CopyBuffer(sourceHandle.buffer, targetHandle.buffer);
            }
            m_Replay = true;
        }

        internal TextureHandle CopyReflection(CommandBuffer commands, int slot, in TextureHandle sourceHandle)
        {
            TextureHandle targetHandle = m_History.GetWriteTexture(s_ReflectionIDs[slot], sourceHandle.descriptor);
            commands.CopyTexture(sourceHandle.texture.rt, targetHandle.texture.rt);
            return targetHandle;
        }
#endif

        public void BeginFrame() => m_History.BeginFrame();

        public void GraphFailed(bool queueUncertain)
        {
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
            m_Replay = false;
#endif
            m_History.GraphFailed(queueUncertain);
        }

        public void CommitFrame()
        {
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
            if (m_HasReplayStorage)
            {
                m_History.RollbackPending();
                m_HasReplayStorage = false;
            }
#endif
            m_History.CommitFrame();
        }

        public void RollbackPending()
        {
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
            if (m_Replay)
            {
                m_Replay = false;
                return;
            }
#endif
            m_History.RollbackPending();
        }

        public void FlushRetired(ResourceReuseFence fence) => m_History.FlushRetired(fence);

        public void Dispose() => m_History.Dispose();
    }
}
