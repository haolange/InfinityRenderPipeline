using System;
using UnityEngine;
using UnityEngine.Rendering;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using InfinityTech.Rendering.GPUResource;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine.Rendering.RendererUtils;

namespace InfinityTech.Rendering.RenderGraph
{
    public struct RGContext
    {
        public RGObjectPool objectPool;
        internal CommandBuffer cmdBuffer;
        // The graph's own factory: every encoder resolves graph handles through it, never through a global.
        internal RGResourceFactory resources;
        public ScriptableRenderContext scriptableRenderContext;
        internal RGRendererListContext rendererLists;
        internal IRGGraphExtension extension;
    }

    internal struct RGPassCompileInfo
    {
        public IRGPass pass;
        public int refCount;
        public int syncToPassIndex; // Index of the pass that needs to be waited for.
        public int syncFromPassIndex; // Smaller pass index that waits for this pass.
        public bool culled;
        public bool hasSideEffect;
        public bool needGraphicsFence;
        public GraphicsFence fence, completionFence;
        public bool needResourceFence;
        public List<int>[] resourceCreateList;
        public List<int>[] resourceReleaseList;
        public bool enablePassCulling { get { return pass.enablePassCulling; } }
        public bool enableAsyncCompute;
        public int segment;
        public int mergeGroup;
        public int subpass;
        public bool mergeFirst, mergeLast;
        public bool useNativeInputAttachments;
        public string cullReason;
        public List<ProfilingSampler> beginSamples;
        public List<ProfilingSampler> endSamples;
        public List<ProfilingSampler> subpassBeginSamples;
        public List<ProfilingSampler> subpassEndSamples;

        public void Reset(IRGPass pass, bool asyncComputeSupported)
        {
            this.pass = pass;
            enableAsyncCompute = pass.enableAsyncCompute && asyncComputeSupported;

            int resourceTypeCount = (int)ERGResourceType.Max;
            if (resourceCreateList == null || resourceCreateList.Length != resourceTypeCount)
            {
                resourceCreateList = new List<int>[resourceTypeCount];
                resourceReleaseList = new List<int>[resourceTypeCount];
                for (int i = 0; i < resourceTypeCount; ++i)
                {
                    resourceCreateList[i] = new List<int>();
                    resourceReleaseList[i] = new List<int>();
                }
            }

            for (int i = 0; i < resourceTypeCount; ++i)
            {
                resourceCreateList[i].Clear();
                resourceReleaseList[i].Clear();
            }

            refCount = 0;
            culled = false;
            hasSideEffect = false;
            syncToPassIndex = -1;
            syncFromPassIndex = -1;
            needGraphicsFence = false;
            fence = completionFence = default;
            needResourceFence = false;
            segment = -1;
            mergeGroup = -1;
            subpass = 0;
            mergeFirst = mergeLast = false;
            useNativeInputAttachments = false;
            cullReason = null;
            if (beginSamples == null)
            {
                beginSamples = new List<ProfilingSampler>(2);
            }
            if (endSamples == null)
            {
                endSamples = new List<ProfilingSampler>(2);
            }
            if (subpassBeginSamples == null)
            {
                subpassBeginSamples = new List<ProfilingSampler>(2);
            }
            if (subpassEndSamples == null)
            {
                subpassEndSamples = new List<ProfilingSampler>(2);
            }
            beginSamples.Clear();
            endSamples.Clear();
            subpassBeginSamples.Clear();
            subpassEndSamples.Clear();
        }
    }

    internal struct RGResourceCompileInfo
    {
        public int refCount;
        public int lastGraphicsUse, lastComputeUse;
        public bool cullClosed;
        public List<int> consumers;
        public List<int> producers;

        public void Reset()
        {
            if (producers == null)
                producers = new List<int>();
            if (consumers == null)
                consumers = new List<int>();

            producers.Clear();
            consumers.Clear();
            lastGraphicsUse = lastComputeUse = -1;
            cullClosed = false;
            refCount = 0;
        }
    }

    public partial class RGBuilder
    {
        public string name;
        // Label of the next Execute in the RenderGraph Viewer (the pipeline sets the camera name).
        public string debugLabel;
        RGResourceFactory m_Resources;
        readonly List<RGProfileScope> m_ProfileScopes = new List<RGProfileScope>(8);
        readonly List<RGProfileScope> m_OpenScopes = new List<RGProfileScope>(4);
        readonly List<RGNativePassGroup> m_NativeGroups = new List<RGNativePassGroup>(8);
        // Set by the owner of graph-level work that the core does not model, such as mesh draw lists.
        internal IRGGraphExtension extension;
        bool m_ExtensionContributed;
        internal int passCount => m_PassList.Count;
        internal IRGPass GetPass(int index) => m_PassList[index];
        internal bool IsCulled(int passIndex) => m_PassCompileInfos[passIndex].culled;
        internal T[] GetRecordingArray<T>(int count) => m_ObjectPool.GetRecordingArray<T>(count);

        internal T[] GetTempArray<T>(int count) => m_ObjectPool.GetTempArray<T>(count);

#if UNITY_EDITOR || DEVELOPMENT_BUILD
        // Set by a diagnostics session; null otherwise.
        internal static IRGExecutionObserver executionObserver;
#endif

        List<IRGPass> m_PassList = new List<IRGPass>(64);
        // Passes declared outside the sequence. Compile inserts each one; Clear releases any that were not inserted.
        readonly List<IRGPass> m_DeclaredPasses = new List<IRGPass>(16);
        readonly List<IRGPass> m_PlacedPasses = new List<IRGPass>(128);
        readonly List<RGNativePassGroup> m_ProvisionalGroups = new List<RGNativePassGroup>(8);
        int[] m_ProvisionalGroupStart = Array.Empty<int>();
        int[] m_DeclaredInsertAt = Array.Empty<int>();
        int[] m_DeclaredGroupLimit = Array.Empty<int>();
        int[] m_DeclaredOrder = Array.Empty<int>();
        int[] m_DeclaredEdgeBefore = Array.Empty<int>();
        int[] m_DeclaredEdgeAfter = Array.Empty<int>();
        int m_DeclaredEdgeCount;
        RGObjectPool m_ObjectPool = new RGObjectPool();
        DynamicArray<RGPassCompileInfo> m_PassCompileInfos;
        DynamicArray<RGResourceCompileInfo>[] m_ResourcesCompileInfos;
        RGRendererListContext m_RendererListRecords = new RGRendererListContext();

        readonly bool m_AsyncComputeSupported;
        readonly bool m_DepthInputAttachmentSupported;
        readonly bool m_ColorInputAttachmentSupported;

        public RGBuilder(string name, ResourcePool resourcePool = null)
            : this(name, resourcePool, SystemInfo.supportsAsyncCompute, SystemInfo.supportsDepthAttachmentAsInputAttachment, true) { }

        // The capabilities are frozen for this graph. Tests can compile every topology
        // without submitting unsupported work on the host device.
        internal RGBuilder(string name, ResourcePool resourcePool, bool asyncComputeSupported)
            : this(name, resourcePool, asyncComputeSupported, SystemInfo.supportsDepthAttachmentAsInputAttachment, true) { }

        internal RGBuilder(string name, ResourcePool resourcePool, bool asyncComputeSupported, bool depthInputAttachmentSupported, bool colorInputAttachmentSupported = true)
        {
            m_AsyncComputeSupported = asyncComputeSupported;
            m_DepthInputAttachmentSupported = depthInputAttachmentSupported;
            m_ColorInputAttachmentSupported = colorInputAttachmentSupported;
            this.name = name;
            this.m_Resources = new RGResourceFactory(resourcePool);
            this.m_PassCompileInfos = new DynamicArray<RGPassCompileInfo>();
            this.m_ResourcesCompileInfos = new DynamicArray<RGResourceCompileInfo>[(int)ERGResourceType.Max];

            for (int i = 0; i < (int)ERGResourceType.Max; ++i)
            {
                this.m_ResourcesCompileInfos[i] = new DynamicArray<RGResourceCompileInfo>();
            }
            scoper = new RGScoper(this);
        }

        // Semantic names of this graph's resources; they live exactly as long as the recorded graph and clear with it.
        public RGScoper scoper
        {
            get;
        }

        public void SetTextureCapacity(TextureCapacityContext capacity) => m_Resources.textureCapacity = capacity;

        /// <summary>
        /// Record renderer list parameters. The native list is created after pass culling, only for a consumed list.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public RGRendererListHandle CreateRendererList(in RendererListParams parameters)
        {
            return m_RendererListRecords.Declare(parameters);
        }

        /// <summary>
        /// Record shadow drawing settings. CreateShadowRendererList runs after pass culling.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public RGRendererListHandle CreateShadowRendererList(in ShadowDrawingSettings settings)
        {
            return m_RendererListRecords.DeclareShadow(settings);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public RGBufferHandle ImportBuffer(in BufferHandle bufferHandle)
        {
            return m_Resources.ImportBuffer(bufferHandle);
        }

        public RGBufferHandle ImportBuffer(GraphicsBuffer buffer, string name)
        {
            return m_Resources.ImportBuffer(buffer, name);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public RGBufferHandle CreateBuffer(in BufferDescriptor descriptor)
        {
            return m_Resources.CreateBuffer(descriptor);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public RGBufferHandle CreateBuffer(in RGBufferHandle bufferHandle)
        {
            return m_Resources.CreateBuffer(m_Resources.GetBufferDescriptor(bufferHandle.handle));
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public BufferDescriptor GetBufferDescriptor(in RGBufferHandle bufferHandle)
        {
            return m_Resources.GetBufferDescriptor(bufferHandle.handle);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public RGTextureHandle ImportTexture(RTHandle texture)
        {
            return m_Resources.ImportTexture(texture);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public RGTextureHandle ImportTexture(in TextureHandle textureHandle)
        {
            return m_Resources.ImportTexture(textureHandle.texture, textureHandle.descriptor);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public RGTextureHandle ImportBackbuffer(in RenderTargetIdentifier backBuffer, in TextureDescriptor descriptor)
        {
            return m_Resources.ImportBackbuffer(backBuffer, descriptor);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public RGTextureHandle CreateTexture(in RGTextureHandle textureHandle)
        {
            return m_Resources.CreateTexture(m_Resources.GetTextureDescriptor(textureHandle.handle));
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public RGTextureHandle CreateTexture(in TextureDescriptor descriptor)
        {
            return m_Resources.CreateTexture(descriptor);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public TextureDescriptor GetTextureDescriptor(in RGTextureHandle textureHandle)
        {
            return m_Resources.GetTextureDescriptor(textureHandle.handle);
        }

        internal string GetTextureProducer(in RGTextureHandle textureHandle, out string queue) => GetProducer(textureHandle.handle, out queue);
        internal string GetBufferProducer(in RGBufferHandle bufferHandle, out string queue) => GetProducer(bufferHandle.handle, out queue);

        string GetProducer(in RGResourceHandle handle, out string queue)
        {
            m_Resources.RequireLive(handle, "GetProducer");
            for (int i = m_PassList.Count - 1; i >= 0; --i)
            {
                IRGPass pass = m_PassList[i];
                if (!pass.resourceWriteLists[handle.iType].Contains(handle))
                {
                    continue;
                }
                queue = m_AsyncComputeSupported && pass.enableAsyncCompute ? "AsyncCompute" : "Graphics";
                return pass.name;
            }
            // A persistent import can be read without being produced again in this graph (for example,
            // an OnDemand shadow cache hit). Keep that external provenance distinct from a frame pass.
            m_Resources.DescribeResource(handle.iType, handle.index, out string name, out bool imported, out _);
            if (imported)
            {
                queue = "External";
                return "Imported: " + name;
            }
            throw new InvalidOperationException("Capture source has no recorded producer.");
        }

        internal string DescribeCompiledGraph()
        {
            var text = new System.Text.StringBuilder();
            text.AppendLine("index|name|type|queue|culled|waitForPass|signalsToPass|reads|writes|creates|releases|fence");
            for (int i = 0; i < m_PassCompileInfos.size; ++i)
            {
                ref RGPassCompileInfo info = ref m_PassCompileInfos[i];
                IRGPass pass = info.pass;
                text.Append(i).Append('|').Append(pass.name).Append('|').Append(pass.passType).Append('|')
                    .Append(info.enableAsyncCompute ? "AsyncCompute" : "Graphics").Append('|').Append(info.culled)
                    .Append('|').Append(info.syncToPassIndex).Append('|').Append(info.syncFromPassIndex).Append('|');
                foreach (var list in pass.resourceReadLists)
                    foreach (RGResourceHandle resourceHandle in list)
                    {
                        text.Append(resourceHandle.type).Append(':').Append(resourceHandle.index).Append(',');
                    }
                text.Append('|');
                foreach (var list in pass.resourceWriteLists)
                    foreach (RGResourceHandle resourceHandle in list)
                    {
                        text.Append(resourceHandle.type).Append(':').Append(resourceHandle.index).Append(',');
                    }
                text.Append('|');
                for (int type = 0; type < (int)ERGResourceType.Max; type++)
                    foreach (int resource in info.resourceCreateList[type])
                    {
                        text.Append((ERGResourceType)type).Append(':').Append(resource).Append(',');
                    }
                text.Append('|');
                for (int type = 0; type < (int)ERGResourceType.Max; type++)
                    foreach (int resource in info.resourceReleaseList[type])
                    {
                        text.Append((ERGResourceType)type).Append(':').Append(resource).Append(',');
                    }
                text.Append('|').Append(info.needGraphicsFence);
                text.Append('|').Append(info.segment).Append('|').Append(info.mergeGroup);
                text.AppendLine();
            }
            return text.ToString();
        }

        internal int CompiledPassCount => m_PassCompileInfos.size;

        internal RGPassCompileInfo CompiledPass(int index) => m_PassCompileInfos[index];

        internal int NativeGroupCount => m_NativeGroups.Count;

        internal RGNativePassGroup NativeGroup(int index) => m_NativeGroups[index];

        internal RenderBufferStoreAction CompiledGroupAttachmentStore(int groupIndex, int attachmentIndex) => StoreOfGroupAttachment(m_NativeGroups[groupIndex], attachmentIndex);

        // The compiled graph for the RenderGraph Viewer; valid between CompilePass and ClearPass.
        internal RGGraphSnapshot CaptureDebugSnapshot()
        {
            var snapshot = new RGGraphSnapshot { label = string.IsNullOrEmpty(debugLabel) ? name : debugLabel, frame = Time.frameCount };
            int[] offsets = new int[(int)ERGResourceType.Max];
            for (int type = 0; type < (int)ERGResourceType.Max; ++type)
            {
                offsets[type] = snapshot.resources.Count;
                int count = m_Resources.GetResourceCount(type);
                for (int i = 0; i < count; ++i)
                {
                    m_Resources.DescribeResource(type, i, out string resourceName, out bool imported, out string description);
                    RGResourceHandle handle = m_Resources.LiveHandle((ERGResourceType)type, i);
                    TextureDescriptor texture = type == (int)ERGResourceType.Texture ? m_Resources.GetTextureDescriptor(handle) : default;
                    snapshot.resources.Add(new RGResourceSnapshot
                    {
                        type = (ERGResourceType)type, index = i, name = resourceName, imported = imported, description = description,
                        firstUse = -1, lastUse = -1, createPass = -1, releasePass = -1,
                        estimatedBytes = imported ? 0 : type == (int)ERGResourceType.Texture ? texture.EstimateBytes() : m_Resources.GetBufferDescriptor(handle).EstimateBytes(),
                        memoryless = type == (int)ERGResourceType.Texture && texture.memoryless != RenderTextureMemoryless.None
                    });
                }
            }

            var scratch = new List<int>(16);
            for (int passIndex = 0; passIndex < m_PassCompileInfos.size; ++passIndex)
            {
                ref RGPassCompileInfo info = ref m_PassCompileInfos[passIndex];
                IRGPass pass = info.pass;
                int[] reads = FlattenHandles(pass.resourceReadLists, offsets, scratch);
                int[] inputAttachments = Array.Empty<int>();
                if (pass.inputAttachmentMaxIndex >= 0)
                {
                    int inputCount = pass.inputAttachmentMaxIndex + 1;
                    inputAttachments = new int[inputCount];
                    int textureOffset = offsets[(int)ERGResourceType.Texture];
                    for (int slot = 0; slot < inputCount; ++slot)
                    {
                        RGTextureHandle inputHandle = pass.inputAttachmentsHandle[slot];
                        inputAttachments[slot] = inputHandle.IsValid() ? textureOffset + inputHandle.handle.index : -1;
                    }
                }
                int[] writes = FlattenHandles(pass.resourceWriteLists, offsets, scratch);
                int[] creates = FlattenIndices(info.resourceCreateList, offsets, scratch);
                int[] releases = FlattenIndices(info.resourceReleaseList, offsets, scratch);
                snapshot.passes.Add(new RGPassSnapshot
                {
                    name = pass.name, type = pass.passType, asyncCompute = info.enableAsyncCompute, culled = info.culled,
                    allowCulling = !info.hasSideEffect, waitsForPass = info.syncToPassIndex, signalsToPass = info.syncFromPassIndex,
                    graphicsFence = info.needGraphicsFence, segment = info.segment, mergeGroup = info.mergeGroup, subpass = info.subpass,
                    cullReason = info.cullReason, reads = reads, inputAttachments = inputAttachments,
                    nativeInputAttachments = info.useNativeInputAttachments, writes = writes, creates = creates, releases = releases
                });
                if (info.segment >= snapshot.segmentCount)
                {
                    snapshot.segmentCount = info.segment + 1;
                }

                if (!info.culled)
                {
                    MarkUse(snapshot, reads, passIndex);
                    MarkUse(snapshot, writes, passIndex);
                }
                foreach (int resource in creates)
                {
                    RGResourceSnapshot entry = snapshot.resources[resource];
                    if (!entry.imported)
                    {
                        entry.createPass = passIndex;
                        snapshot.resources[resource] = entry;
                    }
                }
                foreach (int resource in releases)
                {
                    RGResourceSnapshot entry = snapshot.resources[resource];
                    if (!entry.imported)
                    {
                        entry.releasePass = passIndex;
                        snapshot.resources[resource] = entry;
                    }
                }
            }
            // Peak of the bytes of graph-owned resources live at the same pass; the pool may reuse allocations below it.
            long peak = 0;
            for (int passIndex = 0; passIndex < snapshot.passes.Count; ++passIndex)
            {
                long live = 0;
                foreach (RGResourceSnapshot resource in snapshot.resources)
                {
                    if (!resource.imported && resource.firstUse >= 0 && resource.firstUse <= passIndex && passIndex <= resource.lastUse)
                    {
                        live += resource.estimatedBytes;
                    }
                }
                peak = System.Math.Max(peak, live);
            }
            snapshot.peakLiveBytes = peak;
            return snapshot;
        }

        static int[] FlattenHandles(List<RGResourceHandle>[] lists, int[] offsets, List<int> scratch)
        {
            scratch.Clear();
            for (int type = 0; type < lists.Length && type < offsets.Length; ++type)
                foreach (RGResourceHandle handle in lists[type])
                {
                    scratch.Add(offsets[type] + handle.index);
                }
            return scratch.ToArray();
        }

        static int[] FlattenIndices(List<int>[] lists, int[] offsets, List<int> scratch)
        {
            scratch.Clear();
            for (int type = 0; type < lists.Length && type < offsets.Length; ++type)
                foreach (int index in lists[type])
                {
                    scratch.Add(offsets[type] + index);
                }
            return scratch.ToArray();
        }

        static void MarkUse(RGGraphSnapshot snapshot, int[] resources, int passIndex)
        {
            foreach (int resource in resources)
            {
                RGResourceSnapshot entry = snapshot.resources[resource];
                if (entry.firstUse < 0)
                {
                    entry.firstUse = passIndex;
                }
                entry.lastUse = passIndex;
                snapshot.resources[resource] = entry;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public RGTransferPassHandle<T> AddTransferPass<T>(ProfilingSampler profilerSampler) where T : struct
        {
            RGPass<T> transferPass = NewPass<T>(profilerSampler, EPassType.Transfer);
            RegisterPass(transferPass);
            return new RGTransferPassHandle<T>(transferPass, m_Resources);
        }

        /// <summary>
        /// Records a transfer pass outside the sequence. Compile inserts it after the passes that write its inputs
        /// and at the start of the native group that contains its first consumer.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public RGTransferPassHandle<T> DeclareTransferPass<T>(ProfilingSampler profilerSampler) where T : struct
        {
            RGPass<T> transferPass = NewPass<T>(profilerSampler, EPassType.Transfer);
            DeclarePass(transferPass);
            return new RGTransferPassHandle<T>(transferPass, m_Resources);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public RGComputePassHandle<T> AddComputePass<T>(ProfilingSampler profilerSampler) where T : struct
        {
            RGPass<T> computePass = NewPass<T>(profilerSampler, EPassType.Compute);
            RegisterPass(computePass);
            return new RGComputePassHandle<T>(computePass, m_Resources);
        }

        /// <summary>
        /// Records a compute pass outside the sequence. Compile inserts it after the passes that write its inputs
        /// and at the start of the native group that contains its first consumer.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public RGComputePassHandle<T> DeclareComputePass<T>(ProfilingSampler profilerSampler) where T : struct
        {
            RGPass<T> computePass = NewPass<T>(profilerSampler, EPassType.Compute);
            DeclarePass(computePass);
            return new RGComputePassHandle<T>(computePass, m_Resources);
        }

        RGPass<T> NewPass<T>(ProfilingSampler profilerSampler, EPassType passType) where T : struct
        {
            RGPass<T> pass = m_ObjectPool.Get<RGPass<T>>();
            pass.Clear();
            pass.Prepare(passType);
            pass.name = PassName(profilerSampler);
            pass.customSampler = profilerSampler;
            return pass;
        }

        void DeclarePass(IRGPass pass)
        {
            pass.index = -1;
            m_DeclaredPasses.Add(pass);
            NoteProfiledPass(pass);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void BeginProfilingSampler(ProfilingSampler sampler) => BeginProfileRange(sampler);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void EndProfilingSampler(ProfilingSampler sampler) => EndProfileRange(sampler);

        // A pass is named by its profiling sampler. ProfilingSampler.Get returns null in non-development players, which
        // have no profiler; their passes record and execute the same, without a name.
        static string PassName(ProfilingSampler sampler) => sampler != null ? sampler.name : null;

        void RegisterPass(IRGPass pass)
        {
            pass.index = m_PassList.Count;
            m_PassList.Add(pass);
            NoteProfiledPass(pass);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public RGRayTracingPassHandle<T> AddRayTracingPass<T>(ProfilingSampler profilerSampler) where T : struct
        {
            RGPass<T> rayTracingPass = NewPass<T>(profilerSampler, EPassType.RayTracing);
            RegisterPass(rayTracingPass);
            return new RGRayTracingPassHandle<T>(rayTracingPass, m_Resources);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public RGRasterPassHandle<T> AddRasterPass<T>(ProfilingSampler profilerSampler) where T : struct
        {
            RGPass<T> rasterPass = NewPass<T>(profilerSampler, EPassType.Raster);
            RegisterPass(rasterPass);
            return new RGRasterPassHandle<T>(rasterPass, m_Resources, m_RendererListRecords, extension);
        }

        /// <summary>
        /// Drop recorded passes / DrawLists without executing. Safe to call after Execute (no-op on empty).
        /// Ensures visibility refs and GPU payloads are released if recording aborts early.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void ClearRecordedGraph()
        {
            ClearPass();
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Execute(ScriptableRenderContext scriptableRenderContext, CommandBuffer cmdBuffer)
        {
            m_QueueSubmissionFailed = false;
            // Keep frame/camera scopes separate from commands that may be abandoned by a failed pass.
            CommandBuffer graphCommands = CommandBufferPool.Get();
            graphCommands.SetExecutionFlags(CommandBufferExecutionFlags.None);
            RGContext graphContext = new RGContext
            {
                cmdBuffer = graphCommands, resources = m_Resources, objectPool = m_ObjectPool,
                scriptableRenderContext = scriptableRenderContext,
                rendererLists = m_RendererListRecords,
                extension = extension
            };
            System.Runtime.ExceptionServices.ExceptionDispatchInfo failure = null;
            try
            {
                using (RGCpuMarkers.s_ExecutePrepare.Auto())
                {
                    if (cmdBuffer.sizeInBytes != 0)
                    {
                        QueueGraphics(scriptableRenderContext, cmdBuffer);
                        cmdBuffer.Clear();
                    }
                    m_Resources.BeginRender();
                }
                CompilePass();
                using (RGCpuMarkers.s_ExecuteRendererLists.Auto())
                {
                    if (RGDebugSession.captureEnabled)
                    {
                        RGDebugSession.Publish(CaptureDebugSnapshot());
                    }
                    if (m_RendererListRecords.LiveCount > 0)
                    {
                        m_RendererListRecords.CreateLive(new RGContextRendererListCreator(scriptableRenderContext));
                    }
                }
                using (RGCpuMarkers.s_ExecuteSubmit.Auto())
                {
                    ExecutePass(ref graphContext);
                }
            }
            catch (Exception exception)
            {
                failure = System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(exception);
            }
            finally
            {
                graphCommands.Clear();
                CommandBufferPool.Release(graphCommands);
                try
                {
                    using (RGCpuMarkers.s_ExecuteClear.Auto())
                    {
                        ClearPass();
                    }
                }
                catch (Exception cleanupError)
                {
                    if (failure == null)
                    {
                        failure = System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(cleanupError);
                    }
                    else
                    {
                        Debug.LogException(cleanupError);
                    }
                }
            }
            failure?.Throw();
        }

        bool m_QueueSubmissionFailed;
        bool m_UnrecoverableAsyncSubmission;
        internal bool HasQueueSubmissionFailure => m_QueueSubmissionFailed;
        internal bool CanRetireSubmittedResources => !m_UnrecoverableAsyncSubmission;

        internal int RetiredResourceCount => m_Resources.RetiredResourceCount;
        internal void FlushRetiredResources(ResourceReuseFence reuseFence = default) => m_Resources.FlushRetired(reuseFence);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        void ClearPass()
        {
            Exception failure = null;
            scoper.Clear();
            try
            {
                extension?.Clear();
            }
            catch (Exception error)
            {
                failure = error;
            }
            try
            {
                ReleaseAllRendererLists();
            }
            catch (Exception error)
            {
                if (failure == null)
                {
                    failure = error;
                }
                else
                {
                    Debug.LogException(error);
                }
            }
            foreach (var pass in m_DeclaredPasses)
            {
                try
                {
                    pass.Release(m_ObjectPool);
                }
                catch (Exception error)
                {
                    if (failure == null)
                    {
                        failure = error;
                    }
                    else
                    {
                        Debug.LogException(error);
                    }
                }
            }
            m_DeclaredPasses.Clear();
            foreach (var pass in m_PassList)
            {
                try
                {
                    pass.Release(m_ObjectPool);
                }
                catch (Exception error)
                {
                    if (failure == null)
                    {
                        failure = error;
                    }
                    else
                    {
                        Debug.LogException(error);
                    }
                }
            }
            m_PassList.Clear();
            m_ObjectPool.Reset();
            for (int i = 0; i < m_ProfileScopes.Count; ++i)
            {
                m_ScopePool.Push(m_ProfileScopes[i]);
            }
            m_ProfileScopes.Clear();
            m_OpenScopes.Clear();
            for (int i = 0; i < m_NativeGroups.Count; ++i)
            {
                m_NativeGroups[i].Clear();
            }
            m_ExtensionContributed = false;
            try
            {
                m_Resources.Clear();
            }
            catch (Exception error)
            {
                if (failure == null)
                {
                    failure = error;
                }
                else
                {
                    Debug.LogException(error);
                }
            }
            for (int i = 0; i < (int)ERGResourceType.Max; ++i)
            {
                m_ResourcesCompileInfos[i].Clear();
            }
            m_PassCompileInfos.Clear();
            if (failure != null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        void ReleaseAllRendererLists()
        {
            m_RendererListRecords.ReleaseAll();
        }

        /// <summary>Drops any recorded graph (and its extension state), disposes the extension, then releases the resource registry.</summary>
        public void Dispose()
        {
            try
            {
                ClearPass();
            }
            finally
            {
                try
                {
                    extension?.Dispose();
                }
                finally
                {
                    scoper.Dispose();
                    m_Resources.Dispose();
                }
            }
        }
    }

    public struct RGProfilingScope : IDisposable
    {
        RGBuilder m_Builder;
        ProfilingSampler m_Sampler;
        bool m_Disposed;

        public RGProfilingScope(RGBuilder builder, ProfilingSampler sampler)
        {
            m_Builder = builder;
            m_Sampler = sampler;
            m_Disposed = false;
            m_Builder.BeginProfilingSampler(sampler);
        }

        public void Dispose()
        {
            if (m_Disposed)
            {
                return;
            }

            m_Disposed = true;
            m_Builder.EndProfilingSampler(m_Sampler);
        }
    }
}
