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

        private const int DefaultResourceListCapacity = 32;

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
                    // Pre-size per-pass create/release lists so shifting first-write / last-use ownership
                    // as the camera moves does not trigger lazy 0->4->8->16->32 backing-array growth (R17).
                    resourceCreateList[i] = new List<int>(DefaultResourceListCapacity);
                    resourceReleaseList[i] = new List<int>(DefaultResourceListCapacity);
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

    // Repack references by total edge count. Resource indices can shift as visibility changes.
    internal struct RGPassRange
    {
        internal int count;
        private int m_Start;

        internal void Reserve(ref int offset)
        {
            m_Start = offset;
            offset += count;
            count = 0;
        }

        internal void Append(int[] indices, int passIndex)
        {
            indices[m_Start + count++] = passIndex;
        }

        internal readonly ReadOnlySpan<int> Read(int[] indices) => indices.AsSpan(m_Start, count);
    }

    internal struct RGResourceCompileInfo
    {
        public int refCount;
        public int lastGraphicsUse, lastComputeUse;
        public bool cullClosed;
        public RGPassRange consumers;
        public RGPassRange producers;

        public void Reset()
        {
            producers = default;
            consumers = default;
            lastGraphicsUse = lastComputeUse = -1;
            cullClosed = false;
            refCount = 0;
        }
    }

    public partial class RGBuilder
    {
        public string name;
        // Label of the next Execute in the RenderGraph Viewer (the pipeline sets "Frame").
        public string debugLabel;
        private RGResourceFactory m_Resources;
        private readonly List<RGProfileScope> m_ProfileScopes = new List<RGProfileScope>(8);
        internal RGProfiles profiles => m_Resources.profiles;
        private ProfilingSampler currentFeature => m_OpenScopes.Count == 0 ? null : m_OpenScopes[m_OpenScopes.Count - 1].qualified;
        private readonly List<RGProfileScope> m_OpenScopes = new List<RGProfileScope>(4);
        private readonly List<RGScopeRecord> m_ScopeRecords = new List<RGScopeRecord>(8);
        private readonly List<int> m_OpenScopeStack = new List<int>(4);
        private int[] m_ScopeRemainingPasses = Array.Empty<int>();
        private int m_ActiveScopeId;
        private int m_GraphGeneration = 1;
        private int m_NextDeclarationIndex;
        private int m_NextProfileScopeToken;
        private int m_NativeGroupCount;
        private readonly List<RGNativePassGroup> m_NativeGroups = new List<RGNativePassGroup>(8);
        // Set by the owner of graph-level work that the core does not model, such as mesh draw lists.
        internal IRGGraphExtension extension;
        internal Action<int, bool> onScopeCompleted;
        private bool m_ExtensionContributed;
        public RGScopeId currentScopeId => new RGScopeId(m_ActiveScopeId);
        internal int graphGeneration => m_GraphGeneration;
        internal int ScopeCount => m_ScopeRecords.Count;
        internal RGScopeRecord GetScopeRecord(int scopeId) => m_ScopeRecords[scopeId];

#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
        internal void SetScopeDebugTarget(EntityId target)
        {
            RGScopeRecord record = m_ScopeRecords[m_ActiveScopeId];
            record.debugTarget = target;
            m_ScopeRecords[m_ActiveScopeId] = record;
        }
#endif

        internal string GetScopeLabel(int scopeId)
        {
            if ((uint)scopeId >= (uint)m_ScopeRecords.Count)
            {
                return string.Empty;
            }
            ProfilingSampler sampler = m_ScopeRecords[scopeId].sampler;
            if (sampler != null && !string.IsNullOrEmpty(sampler.name))
            {
                return sampler.name;
            }
            return scopeId == 0 ? "Frame" : "Scope " + scopeId;
        }

        internal int passCount => m_PassList.Count;
        internal IRGPass GetPass(int index) => m_PassList[index];
        internal bool IsCulled(int passIndex) => m_PassCompileInfos[passIndex].culled;
        internal T[] GetRecordingArray<T>(int count) => m_ObjectPool.GetRecordingArray<T>(count);

        internal T[] GetTempArray<T>(int count) => m_ObjectPool.GetTempArray<T>(count);

#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
        // Set by a diagnostics session; null otherwise.
        internal static IRGExecutionObserver executionObserver;
        internal ERGSchedulingMode schedulingMode;
        internal uint schedulingSeed;
        // Optional diagnostics override for async-compute A/B profiling; false disables async even when supported.
        internal bool? asyncComputeOverride;
        private bool EffectiveAsyncComputeSupported => m_AsyncComputeSupported && (asyncComputeOverride ?? true);
#else
        private bool EffectiveAsyncComputeSupported => m_AsyncComputeSupported;
#endif

        private List<IRGPass> m_PassList = new List<IRGPass>(64);
        // Passes declared outside the sequence. BuildDependencyGraph integrates them into the DAG; Clear releases any left uncompiled.
        private readonly List<IRGPass> m_DeclaredPasses = new List<IRGPass>(16);
        private readonly List<IRGPass> m_ScheduledPasses = new List<IRGPass>(128);
        private readonly List<RGNativePassGroup> m_ProvisionalGroups = new List<RGNativePassGroup>(8);
        private int[] m_ProvisionalGroupStart = Array.Empty<int>();
        private readonly RGDependencyGraph m_DependencyGraph = new RGDependencyGraph();
        private readonly RGIsAttachmentRaster m_IsAttachmentRaster;
        private readonly RGCanJoinOpenGroup m_CanJoinOpenGroup;
        private readonly RGTryJoinOpenGroup m_TryJoinOpenGroup;
        private RGObjectPool m_ObjectPool = new RGObjectPool();
        private DynamicArray<RGPassCompileInfo> m_PassCompileInfos;
        private DynamicArray<RGPassCompileInfo> m_TempPassCompileInfos;
        private DynamicArray<RGResourceCompileInfo>[] m_ResourcesCompileInfos;
        private int[] m_ResourceUsers = Array.Empty<int>();
        private RGRendererListContext m_RendererListRecords = new RGRendererListContext();

        private readonly bool m_AsyncComputeSupported;
        private readonly bool m_ColorInputAttachmentSupported;

        public RGBuilder(string name, ResourcePool resourcePool = null)
            : this(name, resourcePool, SystemInfo.supportsAsyncCompute, true) { }

        // The capabilities are frozen for this graph. Tests can compile every topology
        // without submitting unsupported work on the host device.
        internal RGBuilder(string name, ResourcePool resourcePool, bool asyncComputeSupported, bool colorInputAttachmentSupported = true)
        {
            m_AsyncComputeSupported = asyncComputeSupported;
            m_ColorInputAttachmentSupported = colorInputAttachmentSupported;
            this.name = name;
            this.m_Resources = new RGResourceFactory(resourcePool);
            this.m_PassCompileInfos = new DynamicArray<RGPassCompileInfo>();
            this.m_TempPassCompileInfos = new DynamicArray<RGPassCompileInfo>();
            this.m_ResourcesCompileInfos = new DynamicArray<RGResourceCompileInfo>[(int)ERGResourceType.Max];
            m_IsAttachmentRaster = IsAttachmentRaster;
            m_CanJoinOpenGroup = CanJoinPass;
            m_TryJoinOpenGroup = TryJoinPass;

            for (int i = 0; i < (int)ERGResourceType.Max; ++i)
            {
                this.m_ResourcesCompileInfos[i] = new DynamicArray<RGResourceCompileInfo>();
            }
            scoper = new RGScoper(this);
            ResetRootScope();
        }

        // Semantic names of this graph's resources; they live exactly as long as the recorded graph and clear with it.
        public RGScoper scoper
        {
            get;
        }

        public void SetTextureCapacity(TextureCapacityContext capacity)
        {
            m_Resources.textureCapacity = capacity;
            RGScopeRecord current = m_ScopeRecords[m_ActiveScopeId];
            current.textureCapacity = capacity;
            m_ScopeRecords[m_ActiveScopeId] = current;
        }

        public RGScopeHandle BeginScope(ProfilingSampler sampler, ERGSchedulingBoundary boundary = ERGSchedulingBoundary.None, Action<bool> onCompleted = null)
        {
            return BeginScope(sampler, m_Resources.textureCapacity, boundary, onCompleted);
        }

        public RGScopeHandle BeginScope(ProfilingSampler sampler, TextureCapacityContext textureCapacity, ERGSchedulingBoundary boundary = ERGSchedulingBoundary.None, Action<bool> onCompleted = null)
        {
            int scopeId = m_ScopeRecords.Count;
            var record = new RGScopeRecord
            {
                id = new RGScopeId(scopeId),
                parentScopeId = new RGScopeId(m_ActiveScopeId),
                sampler = sampler,
                textureCapacity = textureCapacity,
                boundary = boundary,
                passStart = m_PassList.Count,
                declaredPassStart = m_DeclaredPasses.Count,
                declarationIndexStart = m_NextDeclarationIndex,
                bufferStart = m_Resources.GetResourceCount((int)ERGResourceType.Buffer),
                textureStart = m_Resources.GetResourceCount((int)ERGResourceType.Texture),
                constantUnitStart = m_Resources.constants.Length,
                rendererListStart = m_RendererListRecords.Count,
                profileScopeStart = m_ProfileScopes.Count,
                openProfileScopeStart = m_OpenScopes.Count,
                extensionCheckpoint = extension != null ? extension.CaptureScopeCheckpoint() : 0,
                onCompleted = onCompleted
            };
            m_ScopeRecords.Add(record);
            m_OpenScopeStack.Add(scopeId);
            m_ActiveScopeId = scopeId;
            m_Resources.textureCapacity = textureCapacity;
            return new RGScopeHandle(this, record.id, m_GraphGeneration);
        }

        public void EndScope(RGScopeId scopeId)
        {
            int id = scopeId.value;
            if (id <= 0 || id >= m_ScopeRecords.Count)
            {
                throw new InvalidOperationException($"RGBuilder.EndScope: scope {id} is not an active child scope.");
            }
            RGScopeRecord record = m_ScopeRecords[id];
            if (record.discarded)
            {
                return;
            }
            if (record.closed)
            {
                throw new InvalidOperationException($"RGBuilder.EndScope: scope {id} is already closed.");
            }
            if (m_OpenScopeStack.Count == 0 || m_OpenScopeStack[m_OpenScopeStack.Count - 1] != id)
            {
                throw new InvalidOperationException($"RGBuilder.EndScope: scope {id} ended out of order (active scope is {m_ActiveScopeId}).");
            }
            record.closed = true;
            m_ScopeRecords[id] = record;
            m_OpenScopeStack.RemoveAt(m_OpenScopeStack.Count - 1);
            m_ActiveScopeId = m_OpenScopeStack.Count > 0 ? m_OpenScopeStack[m_OpenScopeStack.Count - 1] : 0;
            m_Resources.textureCapacity = m_ScopeRecords[m_ActiveScopeId].textureCapacity;
        }

        internal void EndScope(RGScopeId scopeId, int graphGeneration)
        {
            if (graphGeneration != m_GraphGeneration)
            {
                return;
            }
            int id = scopeId.value;
            if (id <= 0 || id >= m_ScopeRecords.Count)
            {
                return;
            }
            RGScopeRecord record = m_ScopeRecords[id];
            if (record.discarded || record.closed)
            {
                return;
            }
            EndScope(scopeId);
        }

        internal void MarkScopeCompleted(int scopeId, bool succeeded)
        {
            if (scopeId < 0 || scopeId >= m_ScopeRecords.Count)
            {
                throw new ArgumentOutOfRangeException(nameof(scopeId));
            }
            RGScopeRecord record = m_ScopeRecords[scopeId];
            if (record.discarded || record.completed)
            {
                return;
            }
            Action<bool> callback = record.onCompleted;
            record.completed = true;
            record.onCompleted = null;
            m_ScopeRecords[scopeId] = record;
            callback?.Invoke(succeeded);
            onScopeCompleted?.Invoke(scopeId, succeeded);
        }

        private void PrepareScopeCompletion()
        {
            int scopeCount = m_ScopeRecords.Count;
            if (m_ScopeRemainingPasses.Length < scopeCount)
            {
                m_ScopeRemainingPasses = new int[Mathf.NextPowerOfTwo(Mathf.Max(scopeCount, 1))];
            }
            Array.Clear(m_ScopeRemainingPasses, 0, scopeCount);
            for (int passIndex = 0; passIndex < m_PassCompileInfos.size; ++passIndex)
            {
                ref RGPassCompileInfo info = ref m_PassCompileInfos[passIndex];
                if (info.culled)
                {
                    continue;
                }
                int cursor = info.pass.scopeId;
                while (cursor >= 0 && cursor < scopeCount)
                {
                    m_ScopeRemainingPasses[cursor]++;
                    if (cursor == 0)
                    {
                        break;
                    }
                    cursor = m_ScopeRecords[cursor].parentScopeId.value;
                }
            }
        }

        public void DiscardScope(int scopeId)
        {
            if (scopeId < 0 || scopeId >= m_ScopeRecords.Count)
            {
                throw new ArgumentOutOfRangeException(nameof(scopeId), scopeId, $"Scope {scopeId} is outside [0, {m_ScopeRecords.Count - 1}].");
            }
            RGScopeRecord record = m_ScopeRecords[scopeId];
            if (scopeId > 0 && record.discarded)
            {
                return;
            }

            Exception failure = null;
            for (int i = m_PassList.Count - 1; i >= record.passStart; --i)
            {
                IRGPass pass = m_PassList[i];
                try
                {
                    if (pass.queueObserver is IRGPassDiscardObserver discardObserver)
                    {
                        discardObserver.OnDiscarded();
                    }
                }
                catch (Exception error)
                {
                    CaptureRollbackFailure(ref failure, error);
                }
                try
                {
                    pass.Release(m_ObjectPool);
                }
                catch (Exception error)
                {
                    CaptureRollbackFailure(ref failure, error);
                }
                m_PassList.RemoveAt(i);
            }
            for (int i = m_DeclaredPasses.Count - 1; i >= record.declaredPassStart; --i)
            {
                IRGPass pass = m_DeclaredPasses[i];
                try
                {
                    if (pass.queueObserver is IRGPassDiscardObserver discardObserver)
                    {
                        discardObserver.OnDiscarded();
                    }
                }
                catch (Exception error)
                {
                    CaptureRollbackFailure(ref failure, error);
                }
                try
                {
                    pass.Release(m_ObjectPool);
                }
                catch (Exception error)
                {
                    CaptureRollbackFailure(ref failure, error);
                }
                m_DeclaredPasses.RemoveAt(i);
            }
            try
            {
                m_RendererListRecords.TruncateFrom(record.rendererListStart);
            }
            catch (Exception error)
            {
                CaptureRollbackFailure(ref failure, error);
            }
            try
            {
                extension?.TruncateScope(record.extensionCheckpoint);
            }
            catch (Exception error)
            {
                CaptureRollbackFailure(ref failure, error);
            }
            try
            {
                m_Resources.TruncateFrom(record.bufferStart, record.textureStart);
                m_Resources.constants.TruncateFrom(record.constantUnitStart);
            }
            catch (Exception error)
            {
                CaptureRollbackFailure(ref failure, error);
            }
            for (int i = scopeId; i < m_ScopeRecords.Count; ++i)
            {
                if (i == 0 || !m_ScopeRecords[i].discarded)
                {
                    scoper.DiscardScope(i);
                }
            }
            TruncateProfileScopes(record.profileScopeStart, record.openProfileScopeStart, record.declarationIndexStart);
            m_NextDeclarationIndex = record.declarationIndexStart;
            m_ExtensionContributed = false;

            if (scopeId == 0)
            {
                // Keep root scope 0 usable for subsequent scopes after rolling back frame-scope work.
                m_OpenScopeStack.Clear();
                m_ActiveScopeId = 0;
                for (int i = 1; i < m_ScopeRecords.Count; ++i)
                {
                    RGScopeRecord child = m_ScopeRecords[i];
                    child.closed = true;
                    child.discarded = true;
                    child.onCompleted = null;
                    m_ScopeRecords[i] = child;
                }
                m_ScopeRecords[0] = new RGScopeRecord
                {
                    id = RGScopeId.Root,
                    parentScopeId = new RGScopeId(-1),
                    textureCapacity = m_ScopeRecords[0].textureCapacity,
                    boundary = ERGSchedulingBoundary.None
                };
                m_Resources.textureCapacity = m_ScopeRecords[0].textureCapacity;
            }
            else
            {
                for (int i = scopeId; i < m_ScopeRecords.Count; ++i)
                {
                    RGScopeRecord discarded = m_ScopeRecords[i];
                    discarded.closed = true;
                    discarded.discarded = true;
                    discarded.onCompleted = null;
                    m_ScopeRecords[i] = discarded;
                }
                while (m_OpenScopeStack.Count > 0 && m_OpenScopeStack[m_OpenScopeStack.Count - 1] >= scopeId)
                {
                    m_OpenScopeStack.RemoveAt(m_OpenScopeStack.Count - 1);
                }
                m_ActiveScopeId = m_OpenScopeStack.Count > 0 ? m_OpenScopeStack[m_OpenScopeStack.Count - 1] : 0;
                m_Resources.textureCapacity = m_ScopeRecords[m_ActiveScopeId].textureCapacity;
            }

            if (failure != null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
            }
        }

        private void ResetRootScope()
        {
            m_ScopeRecords.Clear();
            m_OpenScopeStack.Clear();
            m_ActiveScopeId = 0;
            m_ScopeRecords.Add(new RGScopeRecord
            {
                id = RGScopeId.Root,
                parentScopeId = new RGScopeId(-1),
                textureCapacity = m_Resources.textureCapacity,
                boundary = ERGSchedulingBoundary.None
            });
        }

        private static void CaptureRollbackFailure(ref Exception failure, Exception error)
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

        /// <summary>
        /// Record renderer list parameters. The native list is created after pass culling, only for a consumed list.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal RGRendererListHandle ImportRendererList(RendererList prepared)
        {
            if (!prepared.isValid)
                throw new System.ArgumentException("Cannot import an invalid renderer list.", nameof(prepared));
            return m_RendererListRecords.Declare(default, prepared);
        }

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

        private string GetProducer(in RGResourceHandle handle, out string queue)
        {
            m_Resources.RequireLive(handle, "GetProducer");
            for (int i = m_PassList.Count - 1; i >= 0; --i)
            {
                IRGPass pass = m_PassList[i];
                if (!pass.resourceWriteLists[handle.iType].Contains(handle))
                {
                    continue;
                }
                queue = EffectiveAsyncComputeSupported && pass.enableAsyncCompute ? "AsyncCompute" : "Graphics";
                return pass.name;
            }
            // A persistent import can be read without being produced again in this graph (for example,
            // an OnDemand shadow cache hit). Keep that external provenance distinct from a frame pass.
            if (m_Resources.IsResourceImported(handle))
            {
                string name = m_Resources.GetResourceName(handle);
                queue = "External";
                return "Imported: " + name;
            }
            throw new InvalidOperationException("Capture source has no recorded producer.");
        }

        private static string SanitizePipeField(string value)
        {
            return string.IsNullOrEmpty(value) ? string.Empty : value.Replace('|', '/').Replace('\n', ' ').Replace('\r', ' ');
        }

        internal string DescribeCompiledGraph()
        {
            var text = new System.Text.StringBuilder();
            text.AppendLine("index|name|type|queue|culled|waitForPass|signalsToPass|reads|writes|creates|releases|fence|segment|mergeGroup|declarationIndex|scopeId|scopeLabel|deps");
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
                text.Append('|').Append(pass.declarationIndex).Append('|').Append(pass.scopeId).Append('|')
                    .Append(SanitizePipeField(GetScopeLabel(pass.scopeId))).Append('|');
                for (int e = 0; e < m_DependencyGraph.EdgeCount; ++e)
                {
                    m_DependencyGraph.GetMappedEdge(e, out int fromPass, out int toPass, out ERGDependencyKind kind, out int resourceType, out int resourceIndex);
                    if (toPass != i)
                    {
                        continue;
                    }
                    text.Append(fromPass).Append(':').Append(kind);
                    if (resourceType >= 0 && resourceIndex >= 0)
                    {
                        text.Append(':').Append((ERGResourceType)resourceType).Append(':').Append(resourceIndex);
                    }
                    text.Append(',');
                }
                text.AppendLine();
            }
            return text.ToString();
        }

        internal int CompiledPassCount => m_PassCompileInfos.size;

        internal RGPassCompileInfo CompiledPass(int index) => m_PassCompileInfos[index];

        internal int NativeGroupCount => m_NativeGroupCount;

        internal RGNativePassGroup NativeGroup(int index) => m_NativeGroups[index];

        internal RenderBufferStoreAction CompiledGroupAttachmentStore(int groupIndex, int attachmentIndex) => StoreOfGroupAttachment(m_NativeGroups[groupIndex], attachmentIndex);

#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
        // Only called on demand after compile and before the graph is submitted.
        internal RGGraphSnapshot CaptureDebugSnapshot(RGGraphSnapshot snapshot = null)
        {
            snapshot ??= new RGGraphSnapshot();
            snapshot.Reset();
            snapshot.label = string.IsNullOrEmpty(debugLabel) ? name : debugLabel;
            snapshot.frame = Time.frameCount;
            snapshot.compileMarkers = RGCpuMarkers.CompileStageNames;
            for (int scopeId = 0; scopeId < m_ScopeRecords.Count; ++scopeId)
            {
                RGScopeRecord scope = m_ScopeRecords[scopeId];
                snapshot.scopes.Add(new RGScopeSnapshot
                {
                    id = scopeId,
                    target = scope.debugTarget,
                    parentScopeId = scope.parentScopeId.value,
                    label = GetScopeLabel(scopeId),
                    boundary = scope.boundary,
                    discarded = scope.discarded
                });
            }
            int[] offsets = snapshot.offsets;
            for (int type = 0; type < (int)ERGResourceType.Max; ++type)
            {
                offsets[type] = snapshot.resources.Count;
                int count = m_Resources.GetResourceCount(type);
                for (int i = 0; i < count; ++i)
                {
                    snapshot.resources.Add(m_Resources.DescribeResource(type, i));
                }
            }

            int referenceCount = 0;
            for (int index = 0; index < m_PassCompileInfos.size; ++index)
            {
                ref RGPassCompileInfo info = ref m_PassCompileInfos[index];
                IRGPass pass = info.pass;
                referenceCount += pass.inputAttachmentMaxIndex + 1
                    + CountReferences(pass.resourceReadLists) + CountReferences(pass.resourceWriteLists)
                    + CountReferences(info.resourceCreateList) + CountReferences(info.resourceReleaseList);
            }
            snapshot.ReserveAccess(referenceCount);
            for (int passIndex = 0; passIndex < m_PassCompileInfos.size; ++passIndex)
            {
                ref RGPassCompileInfo info = ref m_PassCompileInfos[passIndex];
                IRGPass pass = info.pass;
                ArraySegment<int> reads = FlattenHandles(pass.resourceReadLists, snapshot);
                ArraySegment<int> inputAttachments = snapshot.TakeAccess(pass.inputAttachmentMaxIndex + 1);
                for (int slot = 0; slot < inputAttachments.Count; ++slot)
                {
                    RGTextureHandle inputHandle = pass.inputAttachmentsHandle[slot];
                    inputAttachments[slot] = inputHandle.IsValid() ? offsets[(int)ERGResourceType.Texture] + inputHandle.handle.index : -1;
                }
                ArraySegment<int> writes = FlattenHandles(pass.resourceWriteLists, snapshot);
                ArraySegment<int> creates = FlattenIndices(info.resourceCreateList, snapshot);
                ArraySegment<int> releases = FlattenIndices(info.resourceReleaseList, snapshot);
                string scopeLabel = (uint)pass.scopeId < (uint)snapshot.scopes.Count ? snapshot.scopes[pass.scopeId].label : string.Empty;
                snapshot.passes.Add(new RGPassSnapshot
                {
                    declarationIndex = pass.declarationIndex, scopeId = pass.scopeId, scopeLabel = scopeLabel,
                    name = pass.name, localName = pass.customSampler?.name, type = pass.passType, asyncCompute = info.enableAsyncCompute, culled = info.culled,
                    allowCulling = !info.hasSideEffect, waitsForPass = info.syncToPassIndex, signalsToPass = info.syncFromPassIndex,
                    graphicsFence = info.needGraphicsFence, segment = info.segment, mergeGroup = info.mergeGroup, subpass = info.subpass,
                    cullReason = info.cullReason, reads = reads, inputAttachments = inputAttachments,
                    nativeInputAttachments = info.useNativeInputAttachments, writes = writes, creates = creates, releases = releases
                });
                snapshot.recordOrder.Add(passIndex);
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
            // Discarded scopes can leave holes in declaration indices.
            for (int i = 1; i < snapshot.recordOrder.Count; ++i)
            {
                int position = i;
                while (position > 0 && snapshot.passes[snapshot.recordOrder[position - 1]].declarationIndex > snapshot.passes[i].declarationIndex)
                {
                    snapshot.recordOrder[position] = snapshot.recordOrder[position - 1];
                    --position;
                }
                snapshot.recordOrder[position] = i;
            }
            for (int e = 0; e < m_DependencyGraph.EdgeCount; ++e)
            {
                m_DependencyGraph.GetMappedEdge(e, out int fromPass, out int toPass, out ERGDependencyKind kind, out int resourceType, out int resourceIndex);
                if ((uint)fromPass >= (uint)snapshot.passes.Count || (uint)toPass >= (uint)snapshot.passes.Count)
                {
                    continue;
                }
                int resource = (resourceType >= 0 && resourceType < offsets.Length && resourceIndex >= 0)
                    ? offsets[resourceType] + resourceIndex
                    : -1;
                snapshot.edges.Add(new RGDependencyEdgeSnapshot
                {
                    fromPass = fromPass,
                    toPass = toPass,
                    kind = kind,
                    resource = resource
                });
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

        private static int CountReferences<T>(List<T>[] lists)
        {
            int count = 0;
            for (int type = 0; type < (int)ERGResourceType.Max; ++type)
                count += lists[type].Count;
            return count;
        }

        private static ArraySegment<int> FlattenHandles(List<RGResourceHandle>[] lists, RGGraphSnapshot snapshot)
        {
            ArraySegment<int> range = snapshot.TakeAccess(CountReferences(lists));
            int cursor = 0;
            for (int type = 0; type < (int)ERGResourceType.Max; ++type)
                foreach (RGResourceHandle handle in lists[type])
                    range[cursor++] = snapshot.offsets[type] + handle.index;
            return range;
        }

        private static ArraySegment<int> FlattenIndices(List<int>[] lists, RGGraphSnapshot snapshot)
        {
            ArraySegment<int> range = snapshot.TakeAccess(CountReferences(lists));
            int cursor = 0;
            for (int type = 0; type < (int)ERGResourceType.Max; ++type)
                foreach (int index in lists[type])
                    range[cursor++] = snapshot.offsets[type] + index;
            return range;
        }

        private static void MarkUse(RGGraphSnapshot snapshot, ArraySegment<int> resources, int passIndex)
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

#endif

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

        private RGPass<T> NewPass<T>(ProfilingSampler profilerSampler, EPassType passType) where T : struct
        {
            RGPass<T> pass = m_ObjectPool.Get<RGPass<T>>();
            pass.Clear();
            pass.Prepare(passType);
            pass.scopeId = m_ActiveScopeId;
            pass.declarationIndex = m_NextDeclarationIndex++;
            pass.profile = profiles.Resolve(currentFeature, profilerSampler, pass: true);
            pass.name = pass.profile?.name;
            pass.customSampler = profilerSampler;
            return pass;
        }

        private void DeclarePass(IRGPass pass)
        {
            pass.index = -1;
            m_DeclaredPasses.Add(pass);
            NoteProfiledPass(pass);
        }

        public RGProfilingScope Profile(ProfilingSampler sampler) => new RGProfilingScope(this, sampler);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void BeginProfilingSampler(ProfilingSampler sampler) => BeginProfileRange(sampler);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void EndProfilingSampler(ProfilingSampler sampler) => EndProfileRange(sampler);

        private void RegisterPass(IRGPass pass)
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

        internal void Compile()
        {
            m_QueueSubmissionFailed = false;
            using (RGCpuMarkers.s_CompilePrepare.Auto())
            {
                m_Resources.BeginRender();
            }
            CompilePass();
            PrepareScopeCompletion();
        }

        internal void ExecuteCompiled(ScriptableRenderContext scriptableRenderContext, CommandBuffer cmdBuffer)
        {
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
            try
            {
                using (RGCpuMarkers.s_ExecutePrepare.Auto())
                {
                    if (cmdBuffer != null && cmdBuffer.sizeInBytes != 0)
                    {
                        QueueGraphics(scriptableRenderContext, cmdBuffer);
                        cmdBuffer.Clear();
                    }
                }
                using (RGCpuMarkers.s_ExecuteRendererLists.Auto())
                {
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
                    if (RGDebugSession.captureEnabled && !RGDebugSession.paused)
                    {
                        RGDebugSession.Capture(this);
                    }
#endif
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
            finally
            {
                graphCommands.Clear();
                CommandBufferPool.Release(graphCommands);
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Execute(ScriptableRenderContext scriptableRenderContext, CommandBuffer cmdBuffer)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo failure = null;
            try
            {
                Compile();
                ExecuteCompiled(scriptableRenderContext, cmdBuffer);
            }
            catch (Exception exception)
            {
                failure = System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(exception);
            }
            finally
            {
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

        private bool m_QueueSubmissionFailed;
        private bool m_UnrecoverableAsyncSubmission;
        internal bool HasQueueSubmissionFailure => m_QueueSubmissionFailed;
        internal bool CanRetireSubmittedResources => !m_UnrecoverableAsyncSubmission;

        internal int RetiredResourceCount => m_Resources.RetiredResourceCount;
        internal void FlushRetiredResources(ResourceReuseFence reuseFence = default) => m_Resources.FlushRetired(reuseFence);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void ClearPass()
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
                RGProfileScope scope = m_ProfileScopes[i];
                scope.sampler = null;
                scope.qualified = null;
                scope.token = 0;
                scope.passes.Clear();
                m_ScopePool.Push(scope);
            }
            m_ProfileScopes.Clear();
            m_OpenScopes.Clear();
            ResetRootScope();
            m_NextDeclarationIndex = 0;
            unchecked
            {
                ++m_GraphGeneration;
            }
            ClearNativeGroups();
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
            m_TempPassCompileInfos.Clear();
            if (failure != null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void ReleaseAllRendererLists()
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
        private RGBuilder m_Builder;
        private ProfilingSampler m_Sampler;
        private int m_Token;
        private bool m_Disposed;

        public RGProfilingScope(RGBuilder builder, ProfilingSampler sampler)
        {
            m_Builder = builder;
            m_Sampler = sampler;
            m_Token = m_Builder.BeginProfileRange(sampler);
            m_Disposed = false;
        }

        public void Dispose()
        {
            if (m_Disposed)
            {
                return;
            }

            m_Disposed = true;
            m_Builder.EndProfileRangeByToken(m_Token, m_Sampler);
        }
    }
}
