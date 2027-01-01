using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using InfinityTech.Rendering.GPUResource;
using InfinityTech.Core;

namespace InfinityTech.Rendering.RenderGraph
{
    // One instance per builder. Contribute runs once per compile after liveness and does not reorder passes.
    // A declared pass is inserted by PlaceDeclaredPasses before liveness. Clear runs whenever the recorded graph is dropped.
    // The builder owns its extension and disposes it after clearing the recorded graph.
    internal interface IRGGraphExtension : IDisposable
    {
        void Contribute(RGBuilder builder);
        void Clear();
        int CaptureScopeCheckpoint();
        void TruncateScope(int checkpoint);
    }

    internal sealed class RGProfileScope
    {
        public ProfilingSampler sampler;
        internal ProfilingSampler qualified;
        public int token;
        public readonly List<IRGPass> passes = new List<IRGPass>(8);
    }

    internal struct RGGroupAttachment
    {
        public RGTextureHandle textureHandle;
        public RenderBufferLoadAction load;
        public RenderBufferStoreAction store;
        public bool depth;
    }

    internal struct RGGroupSubpass
    {
        public int passIndex;
        public EDepthAccess depthAccess;
        public byte colorCount;
        public byte inputCount;
        public byte c0, c1, c2, c3, c4, c5, c6, c7;
        public byte i0, i1, i2, i3, i4, i5, i6, i7;

        public int Color(int index)
        {
            switch (index)
            {
                case 0:
                    return c0;
                case 1:
                    return c1;
                case 2:
                    return c2;
                case 3:
                    return c3;
                case 4:
                    return c4;
                case 5:
                    return c5;
                case 6:
                    return c6;
                default:
                    return c7;
            }
        }

        public void SetColor(int index, int attachment)
        {
            byte value = (byte)attachment;
            switch (index)
            {
                case 0:
                    c0 = value;
                    break;
                case 1:
                    c1 = value;
                    break;
                case 2:
                    c2 = value;
                    break;
                case 3:
                    c3 = value;
                    break;
                case 4:
                    c4 = value;
                    break;
                case 5:
                    c5 = value;
                    break;
                case 6:
                    c6 = value;
                    break;
                default:
                    c7 = value;
                    break;
            }
        }

        public int Input(int index)
        {
            switch (index)
            {
                case 0:
                    return i0;
                case 1:
                    return i1;
                case 2:
                    return i2;
                case 3:
                    return i3;
                case 4:
                    return i4;
                case 5:
                    return i5;
                case 6:
                    return i6;
                default:
                    return i7;
            }
        }

        public void SetInput(int index, int attachment)
        {
            byte value = (byte)attachment;
            switch (index)
            {
                case 0:
                    i0 = value;
                    break;
                case 1:
                    i1 = value;
                    break;
                case 2:
                    i2 = value;
                    break;
                case 3:
                    i3 = value;
                    break;
                case 4:
                    i4 = value;
                    break;
                case 5:
                    i5 = value;
                    break;
                case 6:
                    i6 = value;
                    break;
                default:
                    i7 = value;
                    break;
            }
        }
    }

    internal sealed class RGNativePassGroup
    {
        public int firstPass = -1;
        public int lastPass = -1;
        public int width, height, samples = 1;
        public int depthAttachment = -1;
        public readonly List<RGGroupAttachment> attachments = new List<RGGroupAttachment>(4);
        public readonly List<RGGroupSubpass> subpasses = new List<RGGroupSubpass>(4);
        public readonly List<IRGPass> joinedPasses = new List<IRGPass>(4);

        public void Clear()
        {
            firstPass = lastPass = -1;
            width = height = 0;
            samples = 1;
            depthAttachment = -1;
            attachments.Clear();
            subpasses.Clear();
            joinedPasses.Clear();
        }
    }

    public partial class RGBuilder
    {
        private struct RGCullItem
        {
            public int type;
            public int index;
        }

        private readonly List<RGCullItem> m_CullStack = new List<RGCullItem>(32);
        private readonly List<(int first, int last)> m_SegmentRanges = new List<(int first, int last)>(8);
        private readonly List<int> m_ProfileIndices = new List<int>(8);
        private readonly List<int> m_SegmentPasses = new List<int>(16);
        // Physical keys released so far in the open segment.
        private readonly HashSet<long> m_SegmentReleases = new HashSet<long>();
        // (effective create pass, physical key) of every created resource, ordered by pass.
        private readonly List<(int pass, long key)> m_SegmentCreates = new List<(int pass, long key)>(32);
        private static readonly Comparison<(int pass, long key)> s_ByCreatePass = (a, b) => a.pass.CompareTo(b.pass);
        private readonly int[][] m_PassLocalOwners = { Array.Empty<int>(), Array.Empty<int>() };
        private readonly Stack<RGProfileScope> m_ScopePool = new Stack<RGProfileScope>(8);

        private bool IsAttachmentRaster(IRGPass pass)
        {
            if (pass.passType != EPassType.Raster || !pass.enableNativeRenderPass)
            {
                return false;
            }
            for (int i = 0; i <= pass.colorBufferMaxIndex; ++i)
            {
                if (pass.colorBufferMipLevels[i] != 0 || pass.colorBufferDepthSlices[i] != 0)
                {
                    return false;
                }
            }
            return pass.depthBufferHandle.IsValid() || pass.colorBufferMaxIndex >= 0 || CanUseNativeInputAttachments(pass);
        }

        private static void Ensure(ref int[] values, int count)
        {
            if (values.Length < count)
            {
                values = new int[Mathf.NextPowerOfTwo(Mathf.Max(count, 1))];
            }
        }

        private static bool PassTouches(List<RGResourceHandle>[] lists, in RGResourceHandle handle)
        {
            List<RGResourceHandle> list = lists[(int)handle.type];
            for (int i = 0; i < list.Count; ++i)
            {
                if (list[i].Equals(handle))
                {
                    return true;
                }
            }
            return false;
        }

        // Declared passes stay out of the recorded sequence. Each one is inserted after every pass that writes an
        // input, at the start of the native group that contains its first consumer, so it does not split that group.
        // Passes that share that insertion point are ordered by their own read/write edges. Creation order breaks ties.
        // A pass with no consumer is inserted after its inputs and then follows ordinary culling.
        private void PlaceDeclaredPasses()
        {
            int declared = m_DeclaredPasses.Count;
            if (declared == 0)
            {
                return;
            }
            int sequenced = m_PassList.Count;
            Ensure(ref m_ProvisionalGroupStart, sequenced);
            Ensure(ref m_DeclaredInsertAt, declared);
            Ensure(ref m_DeclaredGroupLimit, declared);
            Ensure(ref m_DeclaredOrder, declared);
            BuildProvisionalGroupStarts(sequenced);

            for (int i = 0; i < declared; ++i)
            {
                m_DeclaredOrder[i] = i;
                IRGPass pass = m_DeclaredPasses[i];
                int ready = -1;
                RGResourceHandle blockedHandle = default;
                int blockedWriter = -1;
                for (int type = 0; type < (int)ERGResourceType.Max; ++type)
                {
                    List<RGResourceHandle> reads = pass.resourceReadLists[type];
                    for (int r = 0; r < reads.Count; ++r)
                    {
                        RGResourceHandle handle = reads[r];
                        for (int p = sequenced - 1; p >= 0; --p)
                        {
                            if (!PassTouches(m_PassList[p].resourceWriteLists, handle))
                            {
                                continue;
                            }
                            if (p > ready)
                            {
                                ready = p;
                                blockedHandle = handle;
                                blockedWriter = p;
                            }
                            break;
                        }
                    }
                }
                int consumer = -1;
                for (int type = 0; type < (int)ERGResourceType.Max; ++type)
                {
                    List<RGResourceHandle> writes = pass.resourceWriteLists[type];
                    for (int w = 0; w < writes.Count; ++w)
                    {
                        RGResourceHandle handle = writes[w];
                        for (int p = 0; p < sequenced; ++p)
                        {
                            if (!PassTouches(m_PassList[p].resourceReadLists, handle))
                            {
                                continue;
                            }
                            if (consumer < 0 || p < consumer)
                            {
                                consumer = p;
                            }
                            break;
                        }
                    }
                }
                if (consumer < 0)
                {
                    m_DeclaredGroupLimit[i] = -1;
                    m_DeclaredInsertAt[i] = ready + 1;
                    continue;
                }
                int limit = m_ProvisionalGroupStart[consumer];
                if (limit < 0)
                {
                    limit = consumer;
                }
                m_DeclaredGroupLimit[i] = limit;
                if (ready >= limit)
                {
                    throw new InvalidOperationException(
                        $"'{PassLabel(pass)}' reads '{m_Resources.GetResourceName(blockedHandle)}' written by '{PassLabel(m_PassList[blockedWriter])}', which is inside or after the native group of '{PassLabel(m_PassList[consumer])}'.");
                }
                m_DeclaredInsertAt[i] = limit;
            }

            for (int guard = 0; guard <= declared; ++guard)
            {
                bool moved = false;
                for (int i = 0; i < declared; ++i)
                {
                    IRGPass pass = m_DeclaredPasses[i];
                    for (int type = 0; type < (int)ERGResourceType.Max; ++type)
                    {
                        List<RGResourceHandle> reads = pass.resourceReadLists[type];
                        for (int r = 0; r < reads.Count; ++r)
                        {
                            RGResourceHandle handle = reads[r];
                            for (int j = 0; j < declared; ++j)
                            {
                                if (j == i || !PassTouches(m_DeclaredPasses[j].resourceWriteLists, handle))
                                {
                                    continue;
                                }
                                int limit = m_DeclaredGroupLimit[i];
                                if (limit >= 0)
                                {
                                    if (m_DeclaredInsertAt[j] > limit)
                                    {
                                        throw new InvalidOperationException(
                                            $"'{PassLabel(pass)}' reads '{m_Resources.GetResourceName(handle)}' written by '{PassLabel(m_DeclaredPasses[j])}', which cannot be placed before the native group of '{PassLabel(pass)}'s first consumer.");
                                    }
                                }
                                else if (m_DeclaredInsertAt[i] <= m_DeclaredInsertAt[j])
                                {
                                    m_DeclaredInsertAt[i] = m_DeclaredInsertAt[j] + 1;
                                    moved = true;
                                }
                            }
                        }
                    }
                }
                if (!moved)
                {
                    break;
                }
                if (guard == declared)
                {
                    throw new InvalidOperationException("Declared passes read each other's outputs in a cycle.");
                }
            }

            for (int i = 1; i < declared; ++i)
            {
                int key = m_DeclaredOrder[i];
                int at = m_DeclaredInsertAt[key];
                int j = i - 1;
                while (j >= 0)
                {
                    int other = m_DeclaredOrder[j];
                    if (m_DeclaredInsertAt[other] < at || (m_DeclaredInsertAt[other] == at && other < key))
                    {
                        break;
                    }
                    m_DeclaredOrder[j + 1] = other;
                    j--;
                }
                m_DeclaredOrder[j + 1] = key;
            }
            RecordDeclaredEdges(declared);
            OrderDeclaredDependencies(declared);

            int end = sequenced;
            for (int i = 0; i < declared; ++i)
            {
                if (m_DeclaredInsertAt[i] > end)
                {
                    end = m_DeclaredInsertAt[i];
                }
            }
            int needed = sequenced + declared;
            if (m_PlacedPasses.Capacity < needed)
            {
                m_PlacedPasses.Capacity = needed;
            }
            if (m_PassList.Capacity < needed)
            {
                m_PassList.Capacity = needed;
            }
            m_PlacedPasses.Clear();
            int cursor = 0;
            for (int i = 0; i <= end; ++i)
            {
                while (cursor < declared && m_DeclaredInsertAt[m_DeclaredOrder[cursor]] == i)
                {
                    m_PlacedPasses.Add(m_DeclaredPasses[m_DeclaredOrder[cursor]]);
                    cursor++;
                }
                if (i < sequenced)
                {
                    m_PlacedPasses.Add(m_PassList[i]);
                }
            }
            m_PassList.Clear();
            for (int i = 0; i < m_PlacedPasses.Count; ++i)
            {
                IRGPass pass = m_PlacedPasses[i];
                pass.index = i;
                m_PassList.Add(pass);
            }
            m_DeclaredPasses.Clear();
        }

        // A dependency whose passes share an insertion point is ordered here. Creation order remains the order when
        // there is no dependency. A writer that cannot sit at or before the reader's group limit has already thrown.
        private void RecordDeclaredEdges(int declared)
        {
            m_DeclaredEdgeCount = 0;
            for (int i = 0; i < declared; ++i)
            {
                if (m_DeclaredGroupLimit[i] < 0)
                {
                    continue;
                }
                IRGPass pass = m_DeclaredPasses[i];
                for (int type = 0; type < (int)ERGResourceType.Max; ++type)
                {
                    List<RGResourceHandle> reads = pass.resourceReadLists[type];
                    for (int r = 0; r < reads.Count; ++r)
                    {
                        RGResourceHandle handle = reads[r];
                        for (int j = 0; j < declared; ++j)
                        {
                            if (j == i || m_DeclaredInsertAt[j] != m_DeclaredInsertAt[i] || !PassTouches(m_DeclaredPasses[j].resourceWriteLists, handle))
                            {
                                continue;
                            }
                            AddDeclaredEdge(j, i);
                        }
                    }
                }
            }
        }

        private void AddDeclaredEdge(int before, int after)
        {
            for (int edge = 0; edge < m_DeclaredEdgeCount; ++edge)
            {
                if (m_DeclaredEdgeBefore[edge] == before && m_DeclaredEdgeAfter[edge] == after)
                {
                    return;
                }
            }
            int count = m_DeclaredEdgeCount + 1;
            Ensure(ref m_DeclaredEdgeBefore, count);
            Ensure(ref m_DeclaredEdgeAfter, count);
            m_DeclaredEdgeBefore[m_DeclaredEdgeCount] = before;
            m_DeclaredEdgeAfter[m_DeclaredEdgeCount] = after;
            m_DeclaredEdgeCount = count;
        }

        private void OrderDeclaredDependencies(int declared)
        {
            int start = 0;
            while (start < declared)
            {
                int at = m_DeclaredInsertAt[m_DeclaredOrder[start]];
                int end = start + 1;
                while (end < declared && m_DeclaredInsertAt[m_DeclaredOrder[end]] == at)
                {
                    end++;
                }
                if (end - start > 1)
                {
                    OrderOneInsertPoint(start, end);
                }
                start = end;
            }
        }

        private void OrderOneInsertPoint(int start, int end)
        {
            int span = end - start;
            for (int guard = 0; guard < span * span; ++guard)
            {
                bool moved = false;
                for (int edge = 0; edge < m_DeclaredEdgeCount; ++edge)
                {
                    int before = DeclaredPosition(m_DeclaredEdgeBefore[edge], start, end);
                    int after = DeclaredPosition(m_DeclaredEdgeAfter[edge], start, end);
                    if (before < 0 || after < 0 || before <= after)
                    {
                        continue;
                    }
                    int value = m_DeclaredOrder[before];
                    for (int i = before; i > after; --i)
                    {
                        m_DeclaredOrder[i] = m_DeclaredOrder[i - 1];
                    }
                    m_DeclaredOrder[after] = value;
                    moved = true;
                }
                if (!moved)
                {
                    return;
                }
            }
            throw new InvalidOperationException("Declared passes read each other's outputs in a cycle.");
        }

        private int DeclaredPosition(int declaredIndex, int start, int end)
        {
            for (int i = start; i < end; ++i)
            {
                if (m_DeclaredOrder[i] == declaredIndex)
                {
                    return i;
                }
            }
            return -1;
        }

        private RGNativePassGroup RentProvisionalGroup()
        {
            for (int i = 0; i < m_ProvisionalGroups.Count; ++i)
            {
                RGNativePassGroup group = m_ProvisionalGroups[i];
                if (group.firstPass < 0 && group.attachments.Count == 0)
                {
                    return group;
                }
            }
            var created = new RGNativePassGroup();
            m_ProvisionalGroups.Add(created);
            return created;
        }

        private static string PassLabel(IRGPass pass) => string.IsNullOrEmpty(pass.name) ? "declared pass" : pass.name;

        private void BuildProvisionalGroupStarts(int count)
        {
            for (int i = 0; i < m_ProvisionalGroups.Count; ++i)
            {
                m_ProvisionalGroups[i].Clear();
            }
            RGNativePassGroup current = null;
            for (int passIndex = 0; passIndex < count; ++passIndex)
            {
                m_ProvisionalGroupStart[passIndex] = -1;
                IRGPass pass = m_PassList[passIndex];
                if (!IsAttachmentRaster(pass))
                {
                    current = null;
                    continue;
                }
                if (current == null || !TryJoinPass(current, pass))
                {
                    current = RentProvisionalGroup();
                    current.Clear();
                    if (!TryJoinPass(current, pass))
                    {
                        current = null;
                        continue;
                    }
                }
                if (current.firstPass < 0)
                {
                    current.firstPass = passIndex;
                }
                m_ProvisionalGroupStart[passIndex] = current.firstPass;
            }
        }

        private void CompilePass()
        {
            using (RGCpuMarkers.s_CompilePlace.Auto())
            {
                PlaceDeclaredPasses();
            }
            using (RGCpuMarkers.s_CompileCull.Auto())
            {
                RunLiveness();
            }
            using (RGCpuMarkers.s_CompileContribute.Auto())
            {
                if (!m_ExtensionContributed)
                {
                    extension?.Contribute(this);
                    m_ExtensionContributed = true;
                }
            }
            using (RGCpuMarkers.s_CompileRendererLists.Auto())
            {
                CompileRendererLists();
            }
            using (RGCpuMarkers.s_CompileLifetime.Auto())
            {
                UpdateResource();
            }
            using (RGCpuMarkers.s_CompileNativeGroups.Auto())
            {
                BuildNativeGroups();
            }
            using (RGCpuMarkers.s_CompileSegments.Auto())
            {
                BuildSegments();
                ConformGroupsToSegments();
                HoistGroupCreates();
                DeferGroupFencesAndReleases();
                ApplyMemoryless();
            }
            using (RGCpuMarkers.s_CompileProfile.Auto())
            {
                BakeProfileMarkers();
            }
            using (RGCpuMarkers.s_CompileValidate.Auto())
            {
                ValidateGraph();
            }
        }

        private void RunLiveness()
        {
            InitializeCompileData();
            CountPassReference();
            CullingUnusedPass();
        }

        private void InitializeCompileData()
        {
            for (int type = 0; type < (int)ERGResourceType.Max; ++type)
                InitResourceInfoData(m_ResourcesCompileInfos[type], m_Resources.GetResourceCount(type));

            m_PassCompileInfos.Resize(m_PassList.Count);
            for (int i = 0; i < m_PassCompileInfos.size; ++i)
                m_PassCompileInfos[i].Reset(m_PassList[i], m_AsyncComputeSupported);
        }

        private void InitResourceInfoData(DynamicArray<RGResourceCompileInfo> resourceInfos, int count)
        {
            resourceInfos.Resize(count);
            for (int i = 0; i < resourceInfos.size; ++i)
                resourceInfos[i].Reset();
        }

        private void CountPassReference()
        {
            for (int passIndex = 0; passIndex < m_PassCompileInfos.size; ++passIndex)
            {
                ref RGPassCompileInfo passInfo = ref m_PassCompileInfos[passIndex];
                if (!passInfo.pass.enablePassCulling)
                {
                    passInfo.hasSideEffect = true;
                }

                for (int type = 0; type < (int)ERGResourceType.Max; ++type)
                {
                    foreach (var resource in passInfo.pass.resourceReadLists[type])
                    {
                        ref RGResourceCompileInfo info = ref m_ResourcesCompileInfos[type][resource.index];
                        info.consumers.Add(passIndex);
                        info.refCount++;
                    }

                    foreach (var resource in passInfo.pass.resourceWriteLists[type])
                    {
                        ref RGResourceCompileInfo info = ref m_ResourcesCompileInfos[type][resource.index];
                        info.producers.Add(passIndex);
                        passInfo.refCount++;
                        if (passInfo.pass.importedWritesAreSideEffects && m_Resources.IsResourceImported(resource))
                            passInfo.hasSideEffect = true;
                    }

                    foreach (RGResourceHandle temporalHandle in passInfo.pass.temporalResourceList[type])
                    {
                        ref RGResourceCompileInfo info = ref m_ResourcesCompileInfos[type][temporalHandle.index];
                        info.refCount++;
                        info.consumers.Add(passIndex);
                        info.producers.Add(passIndex);
                    }
                }
            }
        }

        private void CullingUnusedPass()
        {
            m_CullStack.Clear();
            for (int type = 0; type < (int)ERGResourceType.Max; ++type)
            {
                DynamicArray<RGResourceCompileInfo> resources = m_ResourcesCompileInfos[type];
                for (int i = 0; i < resources.size; ++i)
                {
                    if (resources[i].refCount == 0)
                        m_CullStack.Add(new RGCullItem { type = type, index = i });
                }
            }

            for (int cursor = 0; cursor < m_CullStack.Count; ++cursor)
            {
                RGCullItem item = m_CullStack[cursor];
                ref RGResourceCompileInfo unused = ref m_ResourcesCompileInfos[item.type][item.index];
                if (unused.cullClosed)
                {
                    continue;
                }
                unused.cullClosed = true;
                foreach (int producerIndex in unused.producers)
                {
                    ref RGPassCompileInfo producer = ref m_PassCompileInfos[producerIndex];
                    producer.refCount--;
                    if (producer.culled || producer.refCount != 0 || producer.hasSideEffect || !producer.enablePassCulling)
                        continue;
                    producer.culled = true;
                    producer.cullReason = "unused output";
                    IRGPass pass = producer.pass;
                    for (int type = 0; type < (int)ERGResourceType.Max; ++type)
                    {
                        foreach (RGResourceHandle resourceHandle in pass.resourceReadLists[type])
                            CloseRead(type, resourceHandle.index);
                        foreach (RGResourceHandle resourceHandle in pass.temporalResourceList[type])
                            CloseRead(type, resourceHandle.index);
                    }
                }
            }
        }

        private void CloseRead(int type, int index)
        {
            ref RGResourceCompileInfo info = ref m_ResourcesCompileInfos[type][index];
            info.refCount--;
            if (info.refCount == 0 && !info.cullClosed)
                m_CullStack.Add(new RGCullItem { type = type, index = index });
        }

        private void UpdatePassSynchronization(ref RGPassCompileInfo currentPassInfo, ref RGPassCompileInfo producerPassInfo, int currentPassIndex, int lastProducer, ref int lastSyncIndex)
        {
            lastSyncIndex = lastProducer;
            currentPassInfo.syncToPassIndex = lastProducer;
            producerPassInfo.needGraphicsFence = true;
            if (producerPassInfo.syncFromPassIndex == -1)
                producerPassInfo.syncFromPassIndex = currentPassIndex;
        }

        private void UpdateResourceSynchronization(ref int lastGraphicsPipeSync, ref int lastComputePipeSync, int currentPassIndex, in RGResourceCompileInfo resourceInfo, bool writesResource)
        {
            ref RGPassCompileInfo current = ref m_PassCompileInfos[currentPassIndex];
            int dependency = -1;
            foreach (int writer in resourceInfo.producers)
            {
                if (writer >= currentPassIndex)
                {
                    break;
                }
                if (!m_PassCompileInfos[writer].culled && m_PassCompileInfos[writer].enableAsyncCompute != current.enableAsyncCompute)
                    dependency = writer;
            }
            if (writesResource)
            {
                foreach (int reader in resourceInfo.consumers)
                {
                    if (reader >= currentPassIndex)
                    {
                        break;
                    }
                    if (!m_PassCompileInfos[reader].culled && m_PassCompileInfos[reader].enableAsyncCompute != current.enableAsyncCompute)
                        dependency = Math.Max(dependency, reader);
                }
            }
            if (dependency < 0)
            {
                return;
            }
            if (current.enableAsyncCompute)
            {
                if (dependency > lastGraphicsPipeSync)
                    UpdatePassSynchronization(ref current, ref m_PassCompileInfos[dependency], currentPassIndex, dependency, ref lastGraphicsPipeSync);
            }
            else if (dependency > lastComputePipeSync)
                UpdatePassSynchronization(ref current, ref m_PassCompileInfos[dependency], currentPassIndex, dependency, ref lastComputePipeSync);
        }

        private int GetLatestValidReadIndex(in RGResourceCompileInfo resourceInfo)
        {
            for (int i = resourceInfo.consumers.Count - 1; i >= 0; --i)
            {
                if (!m_PassCompileInfos[resourceInfo.consumers[i]].culled)
                    return resourceInfo.consumers[i];
            }
            return -1;
        }

        private int GetFirstValidWriteIndex(in RGResourceCompileInfo resourceInfo)
        {
            for (int i = 0; i < resourceInfo.producers.Count; ++i)
            {
                if (!m_PassCompileInfos[resourceInfo.producers[i]].culled)
                    return resourceInfo.producers[i];
            }
            return -1;
        }

        private int GetLatestValidWriteIndex(in RGResourceCompileInfo resourceInfo)
        {
            for (int i = resourceInfo.producers.Count - 1; i >= 0; --i)
            {
                if (!m_PassCompileInfos[resourceInfo.producers[i]].culled)
                    return resourceInfo.producers[i];
            }
            return -1;
        }

        private int LastUse(in RGResourceCompileInfo resourceInfo)
        {
            return Math.Max(GetLatestValidReadIndex(resourceInfo), GetLatestValidWriteIndex(resourceInfo));
        }

        private void UpdateResource()
        {
            int lastComputePipeSync = -1;
            int lastGraphicsPipeSync = -1;
            for (int passIndex = 0; passIndex < m_PassCompileInfos.size; ++passIndex)
            {
                ref RGPassCompileInfo passInfo = ref m_PassCompileInfos[passIndex];
                if (passInfo.culled)
                {
                    continue;
                }
                for (int type = 0; type < (int)ERGResourceType.Max; ++type)
                {
                    var resourcesInfo = m_ResourcesCompileInfos[type];
                    foreach (RGResourceHandle resourceHandle in passInfo.pass.resourceReadLists[type])
                        UpdateResourceSynchronization(ref lastGraphicsPipeSync, ref lastComputePipeSync, passIndex, resourcesInfo[resourceHandle.index], false);
                    foreach (RGResourceHandle resourceHandle in passInfo.pass.resourceWriteLists[type])
                        UpdateResourceSynchronization(ref lastGraphicsPipeSync, ref lastComputePipeSync, passIndex, resourcesInfo[resourceHandle.index], true);
                }
            }

            bool hasAsync = false;
            for (int passIndex = 0; passIndex < m_PassCompileInfos.size; ++passIndex)
                hasAsync |= !m_PassCompileInfos[passIndex].culled && m_PassCompileInfos[passIndex].enableAsyncCompute;

            for (int type = 0; type < (int)ERGResourceType.Max; ++type)
            {
                var resourceInfos = m_ResourcesCompileInfos[type];
                for (int i = 0; i < resourceInfos.size; ++i)
                {
                    ref RGResourceCompileInfo resourceInfo = ref resourceInfos[i];
                    int firstWriteIndex = GetFirstValidWriteIndex(resourceInfo);
                    if (firstWriteIndex != -1)
                        m_PassCompileInfos[firstWriteIndex].resourceCreateList[type].Add(i);

                    int lastUse = LastUse(resourceInfo);
                    if (lastUse == -1)
                    {
                        continue;
                    }
                    m_PassCompileInfos[lastUse].resourceReleaseList[type].Add(i);
                    var handle = m_Resources.LiveHandle((ERGResourceType)type, i);
                    if ((hasAsync || m_AsyncComputeSupported && m_Resources.IsPoolTracked(handle))
                        && (!m_Resources.IsResourceImported(handle) || m_Resources.IsPoolTracked(handle)))
                    {
                        foreach (int passIndex in resourceInfo.consumers)
                        {
                            RecordLastQueueUse(ref resourceInfo, passIndex);
                        }
                        foreach (int passIndex in resourceInfo.producers)
                        {
                            RecordLastQueueUse(ref resourceInfo, passIndex);
                        }
                        if (resourceInfo.lastGraphicsUse >= 0)
                        {
                            m_PassCompileInfos[resourceInfo.lastGraphicsUse].needGraphicsFence = true;
                            m_PassCompileInfos[resourceInfo.lastGraphicsUse].needResourceFence = true;
                        }
                        if (resourceInfo.lastComputeUse >= 0)
                        {
                            m_PassCompileInfos[resourceInfo.lastComputeUse].needGraphicsFence = true;
                            m_PassCompileInfos[resourceInfo.lastComputeUse].needResourceFence = true;
                        }
                    }
                }
            }
        }

        private void RecordLastQueueUse(ref RGResourceCompileInfo resource, int passIndex)
        {
            ref RGPassCompileInfo pass = ref m_PassCompileInfos[passIndex];
            if (pass.culled)
            {
                return;
            }
            if (pass.enableAsyncCompute)
            {
                resource.lastComputeUse = Math.Max(resource.lastComputeUse, passIndex);
            }
            else
            {
                resource.lastGraphicsUse = Math.Max(resource.lastGraphicsUse, passIndex);
            }
        }

        internal ResourceReuseFence GetResourceReuseFence(ERGResourceType type, int index)
        {
            ref RGResourceCompileInfo info = ref m_ResourcesCompileInfos[(int)type][index];
            bool hasGraphics = info.lastGraphicsUse >= 0;
            bool hasCompute = info.lastComputeUse >= 0;
            if (hasGraphics && (!m_PassCompileInfos[info.lastGraphicsUse].needGraphicsFence || !m_PassCompileInfos[info.lastGraphicsUse].needResourceFence))
            {
                throw new InvalidOperationException($"Resource ({type}:{index}) last graphics use '{m_PassCompileInfos[info.lastGraphicsUse].pass.name}' lacks a resource reuse fence.");
            }
            if (hasCompute && (!m_PassCompileInfos[info.lastComputeUse].needGraphicsFence || !m_PassCompileInfos[info.lastComputeUse].needResourceFence))
            {
                throw new InvalidOperationException($"Resource ({type}:{index}) last compute use '{m_PassCompileInfos[info.lastComputeUse].pass.name}' lacks a resource reuse fence.");
            }
            return new ResourceReuseFence
            {
                hasGraphics = hasGraphics, hasCompute = hasCompute,
                graphics = hasGraphics ? m_PassCompileInfos[info.lastGraphicsUse].fence : default,
                compute = hasCompute ? m_PassCompileInfos[info.lastComputeUse].fence : default,
                graphicsCompletion = hasGraphics ? m_PassCompileInfos[info.lastGraphicsUse].completionFence : default,
                computeCompletion = hasCompute ? m_PassCompileInfos[info.lastComputeUse].completionFence : default
            };
        }

        private void CompileRendererLists()
        {
            m_RendererListRecords.ClearConsumers();
            for (int passIndex = 0; passIndex < m_PassCompileInfos.size; ++passIndex)
            {
                ref RGPassCompileInfo passInfo = ref m_PassCompileInfos[passIndex];
                if (passInfo.culled)
                {
                    continue;
                }
                List<RGRendererListHandle> used = passInfo.pass.usedRendererLists;
                if (used == null)
                {
                    continue;
                }
                for (int i = 0; i < used.Count; ++i)
                {
                    RGRendererListHandle listHandle = used[i];
                    if (m_RendererListRecords.IsLive(listHandle))
                        m_RendererListRecords.MarkLiveConsumer(listHandle.index, passIndex);
                }
            }
            m_RendererListRecords.ReleaseUnused();
        }

        private bool TryAttachmentSize(in RGTextureHandle textureHandle, out int width, out int height, out int samples)
        {
            TextureDescriptor descriptor = m_Resources.GetTextureDescriptor(textureHandle.handle);
            width = descriptor.physicalWidth;
            height = descriptor.physicalHeight;
            samples = Math.Max(1, (int)descriptor.msaaSamples);
            return width > 0 && height > 0;
        }

        private static bool SameResource(in RGTextureHandle aHandle, in RGTextureHandle bHandle)
        {
            return aHandle.IsValid() && aHandle.handle.Equals(bHandle.handle);
        }

        private static bool ContainsResource(List<RGResourceHandle> list, in RGResourceHandle targetHandle)
        {
            for (int i = 0; i < list.Count; ++i)
            {
                if (list[i].Equals(targetHandle))
                {
                    return true;
                }
            }
            return false;
        }

        private bool IsDepthTexture(in RGTextureHandle textureHandle)
        {
            TextureDescriptor descriptor = m_Resources.GetTextureDescriptor(textureHandle.handle);
            return descriptor.colorFormat == GraphicsFormat.None
                ? descriptor.depthStencilFormat != GraphicsFormat.None
                : GraphicsFormatUtility.IsDepthFormat(descriptor.colorFormat);
        }

        private bool CanUseNativeInputAttachments(IRGPass pass)
        {
            if (pass.inputAttachmentMaxIndex < 0 || !pass.enableNativeRenderPass || !m_ColorInputAttachmentSupported)
            {
                return false;
            }
            for (int i = 0; i <= pass.inputAttachmentMaxIndex; ++i)
            {
                RGTextureHandle inputHandle = pass.inputAttachmentsHandle[i];
                if (!inputHandle.IsValid() || IsDepthTexture(inputHandle) || ContainsResource(pass.sampledResources, inputHandle.handle))
                {
                    return false;
                }
                for (int c = 0; c <= pass.colorBufferMaxIndex; ++c)
                {
                    if (SameResource(pass.colorBuffersHandle[c], inputHandle))
                    {
                        return false;
                    }
                }
            }
            return true;
        }

        private bool Samples(IRGPass pass, in RGTextureHandle textureHandle)
        {
            if (ContainsResource(pass.sampledResources, textureHandle.handle))
            {
                return true;
            }
            if (pass.inputAttachmentMaxIndex >= 0 && !CanUseNativeInputAttachments(pass))
            {
                for (int i = 0; i <= pass.inputAttachmentMaxIndex; ++i)
                {
                    if (SameResource(pass.inputAttachmentsHandle[i], textureHandle))
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        private bool IsNativeRaster(int passIndex)
        {
            ref RGPassCompileInfo info = ref m_PassCompileInfos[passIndex];
            return !info.culled && IsAttachmentRaster(info.pass);
        }

        private int FindAttachment(RGNativePassGroup group, in RGTextureHandle textureHandle)
        {
            for (int i = 0; i < group.attachments.Count; ++i)
                if (SameResource(group.attachments[i].textureHandle, textureHandle))
                {
                    return i;
                }
            return -1;
        }

        // BeginRenderPass asserts numAttachments <= kMaxSupportedRenderTargets. Depth counts.
        private const int kMaxNativePassAttachments = 8;

        private bool TryAddAttachment(RGNativePassGroup group, in RGTextureHandle textureHandle, RenderBufferLoadAction load, RenderBufferStoreAction store, bool depth, out int attachmentIndex)
        {
            attachmentIndex = FindAttachment(group, textureHandle);
            if (attachmentIndex >= 0)
            {
                if (group.attachments[attachmentIndex].depth != depth || (depth && group.depthAttachment != attachmentIndex))
                {
                    return false;
                }
                return true;
            }
            if (group.attachments.Count >= kMaxNativePassAttachments)
            {
                return false;
            }
            if (!TryAttachmentSize(textureHandle, out int width, out int height, out int samples))
            {
                return false;
            }
            if (group.attachments.Count == 0)
            {
                group.width = width;
                group.height = height;
                group.samples = samples;
            }
            else if (width != group.width || height != group.height || samples != group.samples)
                return false;
            if (depth && group.depthAttachment >= 0)
            {
                return false;
            }
            var added = new RGGroupAttachment { textureHandle = textureHandle, load = load, store = store, depth = depth };
            if (depth)
            {
                // BeginRenderPass requires depth at attachment index 0 whenever a group uses depth.
                if (group.attachments.Count > 0)
                {
                    int movedIndex = group.attachments.Count;
                    group.attachments.Add(group.attachments[0]);
                    group.attachments[0] = added;
                    for (int s = 0; s < group.subpasses.Count; ++s)
                    {
                        RGGroupSubpass subpass = group.subpasses[s];
                        for (int c = 0; c < subpass.colorCount; ++c)
                        {
                            if (subpass.Color(c) == 0)
                            {
                                subpass.SetColor(c, movedIndex);
                            }
                        }
                        for (int i = 0; i < subpass.inputCount; ++i)
                        {
                            if (subpass.Input(i) == 0)
                            {
                                subpass.SetInput(i, movedIndex);
                            }
                        }
                        group.subpasses[s] = subpass;
                    }
                }
                else
                {
                    group.attachments.Add(added);
                }
                attachmentIndex = 0;
                group.depthAttachment = 0;
                return true;
            }
            attachmentIndex = group.attachments.Count;
            group.attachments.Add(added);
            return true;
        }

        private bool TryJoinGroup(RGNativePassGroup group, int passIndex)
        {
            ref RGPassCompileInfo info = ref m_PassCompileInfos[passIndex];
            if (info.segment >= 0 && group.subpasses.Count > 0)
            {
                int firstSegment = m_PassCompileInfos[group.subpasses[0].passIndex].segment;
                if (info.segment != firstSegment)
                {
                    return false;
                }
            }
            return TryJoinPass(group, info.pass);
        }

        private bool ValidateJoinAttachment(RGNativePassGroup group, in RGTextureHandle candidateHandle, bool depth,
            ref bool hasSize, ref int refWidth, ref int refHeight, ref int refSamples,
            ref bool hasDepth, ref RGTextureHandle depthCandidateHandle)
        {
            if (!candidateHandle.IsValid())
            {
                return true;
            }
            int existing = FindAttachment(group, candidateHandle);
            if (existing >= 0)
            {
                return group.attachments[existing].depth == depth && (!depth || group.depthAttachment == existing);
            }
            if (!TryAttachmentSize(candidateHandle, out int width, out int height, out int samples))
            {
                return false;
            }
            if (hasSize)
            {
                if (width != refWidth || height != refHeight || samples != refSamples)
                {
                    return false;
                }
            }
            else
            {
                hasSize = true;
                refWidth = width;
                refHeight = height;
                refSamples = samples;
            }
            if (depth)
            {
                if (hasDepth && !SameResource(depthCandidateHandle, candidateHandle))
                {
                    return false;
                }
                hasDepth = true;
                depthCandidateHandle = candidateHandle;
            }
            return true;
        }

        // Attachment rules shared by the compiled groups and the provisional groups that place declared passes.
        // A failure returns before any attachment is added.
        private bool TryJoinPass(RGNativePassGroup group, IRGPass pass)
        {
            for (int i = 0; i <= pass.colorBufferMaxIndex; ++i)
                if (!pass.colorBuffersHandle[i].IsValid())
                {
                    return false;
                }
            bool useNativeInputs = CanUseNativeInputAttachments(pass);
            int additional = 0;
            if (pass.depthBufferHandle.IsValid() && FindAttachment(group, pass.depthBufferHandle) < 0)
            {
                additional++;
            }
            for (int i = 0; i <= pass.colorBufferMaxIndex; ++i)
            {
                RGTextureHandle colorHandle = pass.colorBuffersHandle[i];
                if (FindAttachment(group, colorHandle) >= 0 || SameResource(colorHandle, pass.depthBufferHandle))
                {
                    continue;
                }
                bool duplicate = false;
                for (int prev = 0; prev < i; ++prev)
                {
                    if (SameResource(pass.colorBuffersHandle[prev], colorHandle))
                    {
                        duplicate = true;
                        break;
                    }
                }
                if (!duplicate)
                {
                    additional++;
                }
            }
            if (useNativeInputs)
            {
                for (int i = 0; i <= pass.inputAttachmentMaxIndex; ++i)
                {
                    RGTextureHandle inputHandle = pass.inputAttachmentsHandle[i];
                    if (FindAttachment(group, inputHandle) >= 0 || SameResource(inputHandle, pass.depthBufferHandle))
                    {
                        continue;
                    }
                    bool duplicate = false;
                    for (int c = 0; c <= pass.colorBufferMaxIndex; ++c)
                    {
                        if (SameResource(pass.colorBuffersHandle[c], inputHandle))
                        {
                            duplicate = true;
                            break;
                        }
                    }
                    for (int prev = 0; !duplicate && prev < i; ++prev)
                    {
                        if (SameResource(pass.inputAttachmentsHandle[prev], inputHandle))
                        {
                            duplicate = true;
                            break;
                        }
                    }
                    if (!duplicate)
                    {
                        additional++;
                    }
                }
            }
            if (group.attachments.Count + additional > kMaxNativePassAttachments)
            {
                return false;
            }
            foreach (RGGroupAttachment attachment in group.attachments)
                if (Samples(pass, attachment.textureHandle))
                {
                    return false;
                }
            for (int p = 0; p < group.joinedPasses.Count; ++p)
            {
                IRGPass earlierPass = group.joinedPasses[p];
                for (int c = 0; c <= pass.colorBufferMaxIndex; ++c)
                {
                    if (Samples(earlierPass, pass.colorBuffersHandle[c]))
                    {
                        return false;
                    }
                }
                if (pass.depthBufferHandle.IsValid() && Samples(earlierPass, pass.depthBufferHandle))
                {
                    if (FindAttachment(group, pass.depthBufferHandle) < 0 || (pass.depthBufferAccess & EDepthAccess.Write) != 0)
                    {
                        return false;
                    }
                }
                if (useNativeInputs)
                {
                    for (int i = 0; i <= pass.inputAttachmentMaxIndex; ++i)
                    {
                        if (Samples(earlierPass, pass.inputAttachmentsHandle[i]) && FindAttachment(group, pass.inputAttachmentsHandle[i]) < 0)
                        {
                            return false;
                        }
                    }
                }
            }
            bool hasSize = group.attachments.Count > 0;
            int refWidth = group.width;
            int refHeight = group.height;
            int refSamples = group.samples;
            bool hasDepth = group.depthAttachment >= 0;
            RGTextureHandle depthCandidateHandle = hasDepth ? group.attachments[group.depthAttachment].textureHandle : default;
            if (!ValidateJoinAttachment(group, pass.depthBufferHandle, true, ref hasSize, ref refWidth, ref refHeight, ref refSamples, ref hasDepth, ref depthCandidateHandle))
            {
                return false;
            }
            for (int i = 0; i <= pass.colorBufferMaxIndex; ++i)
            {
                if (!ValidateJoinAttachment(group, pass.colorBuffersHandle[i], false, ref hasSize, ref refWidth, ref refHeight, ref refSamples, ref hasDepth, ref depthCandidateHandle))
                {
                    return false;
                }
            }
            if (useNativeInputs)
            {
                for (int i = 0; i <= pass.inputAttachmentMaxIndex; ++i)
                {
                    RGTextureHandle inputHandle = pass.inputAttachmentsHandle[i];
                    if (!ValidateJoinAttachment(group, inputHandle, false, ref hasSize, ref refWidth, ref refHeight, ref refSamples, ref hasDepth, ref depthCandidateHandle))
                    {
                        return false;
                    }
                }
            }
            if (pass.depthBufferHandle.IsValid())
                TryAddAttachment(group, pass.depthBufferHandle, pass.depthBufferAction.loadAction, pass.depthBufferAction.storeAction, true, out _);
            for (int i = 0; i <= pass.colorBufferMaxIndex; ++i)
                TryAddAttachment(group, pass.colorBuffersHandle[i], pass.colorBufferActions[i].loadAction, pass.colorBufferActions[i].storeAction, false, out _);
            if (useNativeInputs)
            {
                for (int i = 0; i <= pass.inputAttachmentMaxIndex; ++i)
                {
                    RGTextureHandle inputHandle = pass.inputAttachmentsHandle[i];
                    TryAddAttachment(group, inputHandle, RenderBufferLoadAction.Load, RenderBufferStoreAction.Store, false, out _);
                }
            }
            group.joinedPasses.Add(pass);
            return true;
        }

        private void PushSubpass(RGNativePassGroup group, int passIndex)
        {
            IRGPass pass = m_PassCompileInfos[passIndex].pass;
            bool useNativeInputs = CanUseNativeInputAttachments(pass);
            EDepthAccess depthAccess = pass.depthBufferHandle.IsValid() ? pass.depthBufferAccess : EDepthAccess.Write;
            var subpass = new RGGroupSubpass { passIndex = passIndex, depthAccess = depthAccess };
            for (int i = 0; i <= pass.colorBufferMaxIndex; ++i)
            {
                int attachment = FindAttachment(group, pass.colorBuffersHandle[i]);
                subpass.SetColor(subpass.colorCount, attachment);
                subpass.colorCount++;
            }
            if (useNativeInputs)
            {
                for (int i = 0; i <= pass.inputAttachmentMaxIndex; ++i)
                {
                    RGTextureHandle inputHandle = pass.inputAttachmentsHandle[i];
                    int attachment = FindAttachment(group, inputHandle);
                    subpass.SetInput(subpass.inputCount, attachment);
                    subpass.inputCount++;
                }
            }
            if (group.firstPass < 0)
            {
                group.firstPass = passIndex;
            }
            group.lastPass = passIndex;
            group.subpasses.Add(subpass);
        }

        // Frame and camera graphs alternate on one builder. Only the active prefix belongs to this graph.
        private void ClearNativeGroups()
        {
            for (int i = 0; i < m_NativeGroupCount; ++i)
            {
                m_NativeGroups[i].Clear();
            }
            m_NativeGroupCount = 0;
        }

        private RGNativePassGroup RentGroup()
        {
            if (m_NativeGroupCount == m_NativeGroups.Count)
            {
                m_NativeGroups.Add(new RGNativePassGroup());
            }
            return m_NativeGroups[m_NativeGroupCount++];
        }

        private void ResetNativeGroupState()
        {
            ClearNativeGroups();
            for (int passIndex = 0; passIndex < m_PassCompileInfos.size; ++passIndex)
            {
                ref RGPassCompileInfo info = ref m_PassCompileInfos[passIndex];
                info.mergeGroup = -1;
                info.subpass = 0;
                info.mergeFirst = false;
                info.mergeLast = false;
                info.useNativeInputAttachments = false;
            }
        }

        private void BuildNativeGroups()
        {
            ResetNativeGroupState();
            RGNativePassGroup current = null;
            for (int passIndex = 0; passIndex < m_PassCompileInfos.size; ++passIndex)
            {
                if (m_PassCompileInfos[passIndex].culled)
                {
                    continue;
                }
                if (!IsNativeRaster(passIndex))
                {
                    current = null;
                    continue;
                }
                bool joined = current != null && TryJoinGroup(current, passIndex);
                if (!joined)
                {
                    current = RentGroup();
                    if (!TryJoinGroup(current, passIndex))
                    {
                        current.Clear();
                        --m_NativeGroupCount;
                        current = null;
                        continue;
                    }
                }
                PushSubpass(current, passIndex);
            }
            AssignGroupIndices();
        }

        private void AssignGroupIndices()
        {
            for (int groupIndex = 0; groupIndex < m_NativeGroupCount; ++groupIndex)
            {
                RGNativePassGroup group = m_NativeGroups[groupIndex];
                for (int subpass = 0; subpass < group.subpasses.Count; ++subpass)
                {
                    RGGroupSubpass entry = group.subpasses[subpass];
                    ref RGPassCompileInfo info = ref m_PassCompileInfos[entry.passIndex];
                    info.mergeGroup = groupIndex;
                    info.subpass = subpass;
                    info.mergeFirst = subpass == 0;
                    info.mergeLast = subpass == group.subpasses.Count - 1;
                    info.useNativeInputAttachments = entry.inputCount > 0;
                }
            }
        }

        private static bool PassUsesTexture(in RGPassCompileInfo info, int textureIndex)
        {
            IRGPass pass = info.pass;
            if (pass.depthBufferHandle.IsValid() && pass.depthBufferHandle.handle.index == textureIndex)
            {
                return true;
            }
            for (int i = 0; i <= pass.colorBufferMaxIndex; ++i)
                if (pass.colorBuffersHandle[i].IsValid() && pass.colorBuffersHandle[i].handle.index == textureIndex)
                {
                    return true;
                }
            if (info.useNativeInputAttachments)
            {
                for (int i = 0; i <= pass.inputAttachmentMaxIndex; ++i)
                    if (pass.inputAttachmentsHandle[i].IsValid() && pass.inputAttachmentsHandle[i].handle.index == textureIndex)
                    {
                        return true;
                    }
            }
            return false;
        }

        private void BuildSegments()
        {
            int segment = -1;
            bool open = false;
            bool openAsync = false;
            m_SegmentReleases.Clear();
            CollectSegmentCreates();
            int createCursor = 0;
            for (int passIndex = 0; passIndex < m_PassCompileInfos.size; ++passIndex)
            {
                ref RGPassCompileInfo info = ref m_PassCompileInfos[passIndex];
                if (info.culled)
                {
                    info.segment = -1;
                    continue;
                }
                bool split = !open || info.enableAsyncCompute != openAsync || info.syncToPassIndex >= 0 || info.pass.hasBeforeGraphicsExecute || CreatesReleasedPhysical(passIndex, ref createCursor);
                if (split)
                {
                    segment++;
                    open = true;
                    openAsync = info.enableAsyncCompute;
                    m_SegmentReleases.Clear();
                }
                info.segment = segment;
                NoteReleases(passIndex);
                if (info.mergeGroup < 0)
                {
                    if (info.needGraphicsFence && info.syncFromPassIndex >= 0)
                    {
                        open = false;
                    }
                }
                else if (info.mergeLast)
                {
                    RGNativePassGroup group = m_NativeGroups[info.mergeGroup];
                    for (int s = 0; s < group.subpasses.Count; ++s)
                    {
                        ref RGPassCompileInfo subInfo = ref m_PassCompileInfos[group.subpasses[s].passIndex];
                        if (subInfo.needGraphicsFence && subInfo.syncFromPassIndex >= 0)
                        {
                            open = false;
                            break;
                        }
                    }
                }
            }
        }

        // The pool hands a released allocation to the next create of the same physical descriptor. A segment is queued as a
        // unit, so a create that would take an allocation released earlier in the open segment starts a new segment.
        private long PhysicalKey(int type, int index)
        {
            if (type == (int)ERGResourceType.Buffer)
            {
                return ((long)type << 32) | (uint)m_Resources.GetBufferDescriptor(m_Resources.LiveHandle(ERGResourceType.Buffer, index)).GetHashCode();
            }
            return ((long)type << 32) | (uint)m_Resources.GetTextureDescriptor(m_Resources.LiveHandle(ERGResourceType.Texture, index)).PhysicalDescriptor().GetHashCode();
        }

        // Resources created inside a native render-pass group hoist to the group's first pass (HoistGroupCreates);
        // segment planning uses that position so a hoisted create that overlaps an earlier release splits cleanly.
        private int EffectiveCreatePass(int createPass, int type, int index)
        {
            int effective = createPass;
            if (createPass >= 0 && createPass < m_PassCompileInfos.size)
            {
                int createGroup = m_PassCompileInfos[createPass].mergeGroup;
                if (createGroup >= 0)
                {
                    int groupFirst = m_NativeGroups[createGroup].firstPass;
                    if (groupFirst >= 0 && groupFirst < effective)
                    {
                        effective = groupFirst;
                    }
                }
            }
            if (type != (int)ERGResourceType.Texture)
            {
                return effective;
            }
            for (int passIndex = 0; passIndex < m_PassCompileInfos.size; ++passIndex)
            {
                ref RGPassCompileInfo info = ref m_PassCompileInfos[passIndex];
                if (info.culled || info.mergeGroup < 0 || !PassUsesTexture(in info, index))
                {
                    continue;
                }
                int first = m_NativeGroups[info.mergeGroup].firstPass;
                if (first >= 0 && first < effective)
                {
                    return first;
                }
            }
            return effective;
        }

        private void CollectSegmentCreates()
        {
            m_SegmentCreates.Clear();
            for (int passIndex = 0; passIndex < m_PassCompileInfos.size; ++passIndex)
            {
                ref RGPassCompileInfo info = ref m_PassCompileInfos[passIndex];
                for (int type = 0; type < (int)ERGResourceType.Max; ++type)
                {
                    foreach (int index in info.resourceCreateList[type])
                    {
                        m_SegmentCreates.Add((EffectiveCreatePass(passIndex, type, index), PhysicalKey(type, index)));
                    }
                }
            }
            m_SegmentCreates.Sort(s_ByCreatePass);
        }

        private bool CreatesReleasedPhysical(int passIndex, ref int cursor)
        {
            bool conflict = false;
            for (; cursor < m_SegmentCreates.Count && m_SegmentCreates[cursor].pass <= passIndex; ++cursor)
            {
                conflict |= m_SegmentCreates[cursor].pass == passIndex && m_SegmentReleases.Contains(m_SegmentCreates[cursor].key);
            }
            return conflict;
        }

        private void NoteReleases(int passIndex)
        {
            ref RGPassCompileInfo info = ref m_PassCompileInfos[passIndex];
            for (int type = 0; type < (int)ERGResourceType.Max; ++type)
            {
                foreach (int index in info.resourceReleaseList[type])
                {
                    m_SegmentReleases.Add(PhysicalKey(type, index));
                }
            }
        }

        private void ConformGroupsToSegments()
        {
            bool spans = false;
            for (int i = 0; i < m_NativeGroupCount; ++i)
            {
                RGNativePassGroup group = m_NativeGroups[i];
                int segment = -1;
                for (int s = 0; s < group.subpasses.Count; ++s)
                {
                    int passSegment = m_PassCompileInfos[group.subpasses[s].passIndex].segment;
                    if (segment < 0)
                    {
                        segment = passSegment;
                    }
                    else if (segment != passSegment)
                    {
                        spans = true;
                    }
                }
            }
            if (!spans)
            {
                return;
            }
            m_SegmentRanges.Clear();
            for (int i = 0; i < m_NativeGroupCount; ++i)
            {
                RGNativePassGroup group = m_NativeGroups[i];
                int runFirst = -1;
                int runSegment = -1;
                int previous = -1;
                for (int s = 0; s < group.subpasses.Count; ++s)
                {
                    int passIndex = group.subpasses[s].passIndex;
                    int passSegment = m_PassCompileInfos[passIndex].segment;
                    if (runFirst < 0)
                    {
                        runFirst = passIndex;
                        runSegment = passSegment;
                        previous = passIndex;
                        continue;
                    }
                    if (passSegment != runSegment)
                    {
                        m_SegmentRanges.Add((runFirst, previous));
                        runFirst = passIndex;
                        runSegment = passSegment;
                    }
                    previous = passIndex;
                }
                if (runFirst >= 0)
                {
                    m_SegmentRanges.Add((runFirst, previous));
                }
            }
            RebuildNativeGroupsFromRanges();
        }

        private void RebuildNativeGroupsFromRanges()
        {
            ResetNativeGroupState();
            foreach ((int first, int last) range in m_SegmentRanges)
            {
                RGNativePassGroup group = null;
                for (int passIndex = range.first; passIndex <= range.last; ++passIndex)
                {
                    if (!IsNativeRaster(passIndex))
                    {
                        group = null;
                        continue;
                    }
                    bool joined = group != null && TryJoinGroup(group, passIndex);
                    if (!joined)
                    {
                        group = RentGroup();
                        if (!TryJoinGroup(group, passIndex))
                        {
                            group.Clear();
                            --m_NativeGroupCount;
                            group = null;
                            continue;
                        }
                    }
                    PushSubpass(group, passIndex);
                }
            }
            AssignGroupIndices();
        }

        private void HoistGroupCreates()
        {
            for (int groupIndex = 0; groupIndex < m_NativeGroupCount; ++groupIndex)
            {
                RGNativePassGroup group = m_NativeGroups[groupIndex];
                if (group.subpasses.Count == 0 || group.firstPass < 0)
                {
                    continue;
                }
                foreach (RGGroupAttachment attachment in group.attachments)
                {
                    if (!attachment.textureHandle.IsValid() || m_Resources.IsResourceImported(attachment.textureHandle.handle))
                    {
                        continue;
                    }
                    int index = attachment.textureHandle.handle.index;
                    int type = (int)ERGResourceType.Texture;
                    for (int passIndex = group.firstPass + 1; passIndex <= group.lastPass; ++passIndex)
                    {
                        List<int> creates = m_PassCompileInfos[passIndex].resourceCreateList[type];
                        if (!creates.Remove(index))
                        {
                            continue;
                        }
                        List<int> destination = m_PassCompileInfos[group.firstPass].resourceCreateList[type];
                        if (!destination.Contains(index))
                        {
                            destination.Add(index);
                        }
                    }
                }
                for (int s = 1; s < group.subpasses.Count; ++s)
                {
                    int passIndex = group.subpasses[s].passIndex;
                    if (passIndex == group.firstPass)
                    {
                        continue;
                    }
                    for (int type = 0; type < (int)ERGResourceType.Max; ++type)
                    {
                        List<int> creates = m_PassCompileInfos[passIndex].resourceCreateList[type];
                        if (creates.Count == 0)
                        {
                            continue;
                        }
                        List<int> destination = m_PassCompileInfos[group.firstPass].resourceCreateList[type];
                        for (int i = 0; i < creates.Count; ++i)
                        {
                            int resourceIndex = creates[i];
                            if (!destination.Contains(resourceIndex))
                            {
                                destination.Add(resourceIndex);
                            }
                        }
                        creates.Clear();
                    }
                }
            }
        }

        // Graphics fences, completion fences and resource releases must execute after EndRenderPass on the group's
        // last subpass; emitting a fence inside an active BeginRenderPass corrupts D3D12 command list render-pass state.
        private void DeferGroupFencesAndReleases()
        {
            for (int groupIndex = 0; groupIndex < m_NativeGroupCount; ++groupIndex)
            {
                RGNativePassGroup group = m_NativeGroups[groupIndex];
                if (group.subpasses.Count <= 1 || group.lastPass < 0)
                {
                    continue;
                }
                int lastPass = group.lastPass;
                for (int s = 0; s < group.subpasses.Count - 1; ++s)
                {
                    int passIndex = group.subpasses[s].passIndex;
                    ref RGPassCompileInfo info = ref m_PassCompileInfos[passIndex];
                    if (info.needGraphicsFence)
                    {
                        m_PassCompileInfos[lastPass].needGraphicsFence = true;
                        info.needGraphicsFence = false;
                    }
                    if (info.needResourceFence)
                    {
                        m_PassCompileInfos[lastPass].needResourceFence = true;
                        info.needResourceFence = false;
                    }
                    if (info.syncFromPassIndex >= 0)
                    {
                        int existingSync = m_PassCompileInfos[lastPass].syncFromPassIndex;
                        m_PassCompileInfos[lastPass].syncFromPassIndex = existingSync < 0
                            ? info.syncFromPassIndex
                            : Math.Min(existingSync, info.syncFromPassIndex);
                        info.syncFromPassIndex = -1;
                        for (int downstream = lastPass + 1; downstream < m_PassCompileInfos.size; ++downstream)
                        {
                            if (m_PassCompileInfos[downstream].syncToPassIndex == passIndex)
                            {
                                m_PassCompileInfos[downstream].syncToPassIndex = lastPass;
                            }
                        }
                    }
                    for (int type = 0; type < (int)ERGResourceType.Max; ++type)
                    {
                        List<int> releases = info.resourceReleaseList[type];
                        if (releases.Count == 0)
                        {
                            continue;
                        }
                        List<int> destination = m_PassCompileInfos[lastPass].resourceReleaseList[type];
                        for (int i = 0; i < releases.Count; ++i)
                        {
                            int resourceIndex = releases[i];
                            if (!destination.Contains(resourceIndex))
                            {
                                destination.Add(resourceIndex);
                            }
                        }
                        releases.Clear();
                    }
                }
            }
            for (int type = 0; type < (int)ERGResourceType.Max; ++type)
            {
                DynamicArray<RGResourceCompileInfo> resourceInfos = m_ResourcesCompileInfos[type];
                for (int i = 0; i < resourceInfos.size; ++i)
                {
                    ref RGResourceCompileInfo resourceInfo = ref resourceInfos[i];
                    if (resourceInfo.lastGraphicsUse < 0)
                    {
                        continue;
                    }
                    int groupIndex = m_PassCompileInfos[resourceInfo.lastGraphicsUse].mergeGroup;
                    if (groupIndex < 0)
                    {
                        continue;
                    }
                    int lastPass = m_NativeGroups[groupIndex].lastPass;
                    if (lastPass >= 0 && lastPass != resourceInfo.lastGraphicsUse)
                    {
                        resourceInfo.lastGraphicsUse = lastPass;
                    }
                }
            }
        }

        private RenderBufferStoreAction EffectiveStore(in RGTextureHandle textureHandle, RenderBufferStoreAction declared, int passIndex)
        {
            if (declared != RenderBufferStoreAction.Store || !textureHandle.IsValid() || m_Resources.IsResourceImported(textureHandle.handle))
                return declared;
            ref RGResourceCompileInfo info = ref m_ResourcesCompileInfos[(int)ERGResourceType.Texture][textureHandle.handle.index];
            return LastUse(info) == passIndex ? RenderBufferStoreAction.DontCare : declared;
        }

        internal RenderBufferStoreAction CompiledColorStore(int passIndex, int colorIndex)
        {
            IRGPass pass = m_PassCompileInfos[passIndex].pass;
            return EffectiveStore(pass.colorBuffersHandle[colorIndex], pass.colorBufferActions[colorIndex].storeAction, passIndex);
        }

        internal RenderBufferStoreAction CompiledDepthStore(int passIndex)
        {
            IRGPass pass = m_PassCompileInfos[passIndex].pass;
            return EffectiveStore(pass.depthBufferHandle, pass.depthBufferAction.storeAction, passIndex);
        }

        private void ApplyMemoryless()
        {
            if (!GraphicsConventions.SupportsMemorylessRenderTargets)
            {
                return;
            }
            int type = (int)ERGResourceType.Texture;
            for (int index = 0; index < m_ResourcesCompileInfos[type].size; ++index)
            {
                RGResourceCompileInfo resourceInfo = m_ResourcesCompileInfos[type][index];
                RGTextureHandle textureHandle = m_Resources.TextureHandle(index);
                if (m_Resources.IsResourceImported(textureHandle.handle))
                {
                    continue;
                }
                int group = -1;
                bool attachmentOnly = true;
                bool hasLiveUse = false;
                if (!CheckMemorylessUsers(resourceInfo.producers, textureHandle, index, ref group, ref attachmentOnly, ref hasLiveUse)
                    || !CheckMemorylessUsers(resourceInfo.consumers, textureHandle, index, ref group, ref attachmentOnly, ref hasLiveUse))
                {
                    continue;
                }
                if (!attachmentOnly || !hasLiveUse || group < 0)
                {
                    continue;
                }
                RGNativePassGroup nativeGroup = m_NativeGroups[group];
                int attachmentIndex = FindAttachment(nativeGroup, textureHandle);
                if (attachmentIndex < 0
                    || nativeGroup.attachments[attachmentIndex].load == RenderBufferLoadAction.Load
                    || StoreOfGroupAttachment(nativeGroup, attachmentIndex) != RenderBufferStoreAction.DontCare)
                {
                    continue;
                }
                bool depth = nativeGroup.attachments[attachmentIndex].depth;
                TextureDescriptor descriptor = m_Resources.GetTextureDescriptor(m_Resources.LiveHandle(ERGResourceType.Texture, index));
                // Unity drops memoryless color when the texture is also a UAV.
                if (!depth && descriptor.enableRandomWrite)
                {
                    continue;
                }
                RenderTextureMemoryless memoryless = depth ? RenderTextureMemoryless.Depth : RenderTextureMemoryless.Color;
                if ((int)descriptor.msaaSamples > 1)
                {
                    memoryless |= RenderTextureMemoryless.MSAA;
                }
                descriptor.memoryless = memoryless;
                SetTextureDescriptor(index, descriptor);
            }
        }

        private bool CheckMemorylessUsers(List<int> passIndices, in RGTextureHandle textureHandle, int textureIndex, ref int group, ref bool attachmentOnly, ref bool hasLiveUse)
        {
            for (int i = 0; i < passIndices.Count; ++i)
            {
                int passIndex = passIndices[i];
                ref RGPassCompileInfo info = ref m_PassCompileInfos[passIndex];
                if (info.culled)
                {
                    continue;
                }
                hasLiveUse = true;
                if (info.mergeGroup < 0 || Samples(info.pass, textureHandle) || !PassUsesTexture(in info, textureIndex))
                {
                    attachmentOnly = false;
                    return false;
                }
                if (group < 0)
                {
                    group = info.mergeGroup;
                }
                else if (group != info.mergeGroup)
                {
                    attachmentOnly = false;
                    return false;
                }
            }
            return true;
        }

        private void SetTextureDescriptor(int index, in TextureDescriptor descriptor)
        {
            m_Resources.SetTextureDescriptor(index, descriptor);
        }

        private void BakeProfileMarkers()
        {
            // Emit outer graph scope samplers before feature profiling ranges so begin/end nesting stays LIFO.
            for (int scopeIndex = 0; scopeIndex < m_ScopeRecords.Count; ++scopeIndex)
            {
                RGScopeRecord scope = m_ScopeRecords[scopeIndex];
                if (scope.discarded || scope.sampler == null)
                {
                    continue;
                }
                m_ProfileIndices.Clear();
                for (int passIndex = 0; passIndex < m_PassCompileInfos.size; ++passIndex)
                {
                    ref RGPassCompileInfo info = ref m_PassCompileInfos[passIndex];
                    if (!info.culled && IsPassInScope(info.pass.scopeId, scope.id.value))
                    {
                        m_ProfileIndices.Add(passIndex);
                    }
                }
                EmitProfileRuns(m_ProfileIndices, scope.sampler);
            }

            for (int scopeIndex = 0; scopeIndex < m_ProfileScopes.Count; ++scopeIndex)
            {
                RGProfileScope scope = m_ProfileScopes[scopeIndex];
                m_ProfileIndices.Clear();
                foreach (IRGPass pass in scope.passes)
                {
                    if (pass.index < 0 || pass.index >= m_PassCompileInfos.size || m_PassCompileInfos[pass.index].culled)
                    {
                        continue;
                    }
                    // Recording order is usually execution order. Only declared passes can arrive out of order.
                    int insert = m_ProfileIndices.Count;
                    while (insert > 0 && m_ProfileIndices[insert - 1] > pass.index)
                    {
                        --insert;
                    }
                    if (insert == 0 || m_ProfileIndices[insert - 1] != pass.index)
                    {
                        m_ProfileIndices.Insert(insert, pass.index);
                    }
                }
                EmitProfileRuns(m_ProfileIndices, profiles.localLabels ? scope.sampler : scope.qualified);
            }
        }

        private void EmitProfileRuns(List<int> indices, ProfilingSampler sampler)
        {
            if (indices.Count == 0)
            {
                return;
            }
            int runStart = indices[0];
            int previous = indices[0];
            for (int i = 1; i <= indices.Count; ++i)
            {
                bool boundary = i == indices.Count
                    || indices[i] != previous + 1
                    || m_PassCompileInfos[indices[i]].segment != m_PassCompileInfos[previous].segment;
                if (boundary)
                {
                    EmitProfileRun(runStart, previous, sampler);
                    if (i < indices.Count)
                    {
                        runStart = indices[i];
                    }
                }
                if (i < indices.Count)
                {
                    previous = indices[i];
                }
            }
        }

        private bool IsPassInScope(int passScopeId, int targetScopeId)
        {
            int cursor = passScopeId;
            while (cursor >= 0 && cursor < m_ScopeRecords.Count)
            {
                if (cursor == targetScopeId)
                {
                    return true;
                }
                if (cursor == 0)
                {
                    break;
                }
                cursor = m_ScopeRecords[cursor].parentScopeId.value;
            }
            return false;
        }

        // Keep BeginSample/EndSample strictly outside native render pass boundaries unless a run begins and ends inside the same subpass.
        private void EmitProfileRun(int runStart, int runEnd, ProfilingSampler sampler)
        {
            while (runStart <= runEnd && m_PassCompileInfos[runStart].mergeGroup >= 0 && !m_PassCompileInfos[runStart].mergeFirst)
            {
                m_PassCompileInfos[runStart].subpassBeginSamples.Add(sampler);
                m_PassCompileInfos[runStart].subpassEndSamples.Add(sampler);
                ++runStart;
            }
            while (runEnd >= runStart && m_PassCompileInfos[runEnd].mergeGroup >= 0 && !m_PassCompileInfos[runEnd].mergeLast)
            {
                m_PassCompileInfos[runEnd].subpassBeginSamples.Add(sampler);
                m_PassCompileInfos[runEnd].subpassEndSamples.Add(sampler);
                --runEnd;
            }
            if (runStart <= runEnd)
            {
                m_PassCompileInfos[runStart].beginSamples.Add(sampler);
                m_PassCompileInfos[runEnd].endSamples.Add(sampler);
            }
        }

        private void ValidateGraph()
        {
            RecordPassLocalOwners();
            for (int passIndex = 0; passIndex < m_PassCompileInfos.size; ++passIndex)
            {
                ref RGPassCompileInfo info = ref m_PassCompileInfos[passIndex];
                if (info.culled)
                {
                    continue;
                }
                if (!info.pass.hasExecuteAction)
                    throw new InvalidOperationException($"Render graph pass '{info.pass.name}' was recorded without an execute function.");
                if (info.enableAsyncCompute && info.pass.hasBeforeGraphicsExecute)
                    throw new InvalidOperationException($"Render graph pass '{info.pass.name}' cannot combine async compute with a pre-graphics execute callback.");
                ValidatePassLocal(info.pass, passIndex);
                ValidateReads(info.pass, passIndex);
                if (info.pass.passType == EPassType.Raster)
                    ValidateAttachments(info.pass, passIndex);
                if (info.pass.enableNativeRenderPass && info.mergeGroup >= 0)
                    ValidateNativeGroupPass(in info);
            }
        }

        private void ValidateNativeGroupPass(in RGPassCompileInfo info)
        {
            if (!info.mergeFirst)
            {
                if (info.syncToPassIndex >= 0 || info.resourceCreateList[(int)ERGResourceType.Buffer].Count > 0 || info.resourceCreateList[(int)ERGResourceType.Texture].Count > 0)
                {
                    throw new InvalidOperationException($"Native render-pass subpass '{info.pass.name}' cannot wait or create resources after BeginRenderPass.");
                }
            }
            if (!info.mergeLast)
            {
                if (info.needGraphicsFence || info.needResourceFence || info.syncFromPassIndex >= 0
                    || info.resourceReleaseList[(int)ERGResourceType.Buffer].Count > 0 || info.resourceReleaseList[(int)ERGResourceType.Texture].Count > 0)
                {
                    throw new InvalidOperationException($"Native render-pass subpass '{info.pass.name}' cannot signal fences or release resources before EndRenderPass.");
                }
            }
            if (info.useNativeInputAttachments)
            {
                RGNativePassGroup group = m_NativeGroups[info.mergeGroup];
                RGGroupSubpass subpass = group.subpasses[info.subpass];
                if (subpass.inputCount != info.pass.inputAttachmentMaxIndex + 1)
                {
                    throw new InvalidOperationException($"Native render-pass subpass '{info.pass.name}' input attachment count {subpass.inputCount} does not match declared {info.pass.inputAttachmentMaxIndex + 1}.");
                }
                for (int i = 0; i < subpass.inputCount; ++i)
                {
                    int attachmentIndex = subpass.Input(i);
                    if (attachmentIndex < 0 || attachmentIndex >= group.attachments.Count
                        || !SameResource(group.attachments[attachmentIndex].textureHandle, info.pass.inputAttachmentsHandle[i]))
                    {
                        throw new InvalidOperationException($"Native render-pass subpass '{info.pass.name}' input attachment {i} does not resolve inside its group.");
                    }
                }
            }
        }

        // Each pass-local (temporal) resource has one live owner, recorded once; any other live pass using it is an error.
        private void RecordPassLocalOwners()
        {
            for (int type = 0; type < (int)ERGResourceType.Max; ++type)
            {
                int count = m_ResourcesCompileInfos[type].size;
                if (m_PassLocalOwners[type].Length < count)
                {
                    m_PassLocalOwners[type] = new int[Math.Max(count, Math.Max(16, m_PassLocalOwners[type].Length * 2))];
                }
                Array.Fill(m_PassLocalOwners[type], -1, 0, count);
            }
            for (int passIndex = 0; passIndex < m_PassCompileInfos.size; ++passIndex)
            {
                ref RGPassCompileInfo info = ref m_PassCompileInfos[passIndex];
                if (info.culled)
                {
                    continue;
                }
                for (int type = 0; type < (int)ERGResourceType.Max; ++type)
                {
                    foreach (RGResourceHandle temporalHandle in info.pass.temporalResourceList[type])
                    {
                        int owner = m_PassLocalOwners[type][temporalHandle.index];
                        if (owner >= 0 && owner != passIndex)
                            throw new InvalidOperationException($"Pass-local resource {m_Resources.GetResourceName(temporalHandle)} is used by '{info.pass.name}' but belongs to '{m_PassCompileInfos[owner].pass.name}'.");
                        m_PassLocalOwners[type][temporalHandle.index] = passIndex;
                    }
                }
            }
        }

        private void ValidatePassLocal(IRGPass pass, int passIndex)
        {
            for (int type = 0; type < (int)ERGResourceType.Max; ++type)
            {
                foreach (RGResourceHandle handle in pass.resourceReadLists[type])
                    RequirePassLocalOwner(handle, pass, passIndex);
                foreach (RGResourceHandle handle in pass.resourceWriteLists[type])
                    RequirePassLocalOwner(handle, pass, passIndex);
            }
        }

        private void RequirePassLocalOwner(in RGResourceHandle handle, IRGPass pass, int passIndex)
        {
            int owner = m_PassLocalOwners[handle.iType][handle.index];
            if (owner >= 0 && owner != passIndex)
                throw new InvalidOperationException($"Pass-local resource {m_Resources.GetResourceName(handle)} is used by '{pass.name}' but belongs to '{m_PassCompileInfos[owner].pass.name}'.");
        }

        private void ValidateReads(IRGPass pass, int passIndex)
        {
            for (int type = 0; type < (int)ERGResourceType.Max; ++type)
            {
                foreach (RGResourceHandle handle in pass.resourceReadLists[type])
                {
                    if (m_Resources.IsResourceImported(handle))
                    {
                        continue;
                    }
                    int firstWrite = GetFirstValidWriteIndex(m_ResourcesCompileInfos[type][handle.index]);
                    if (firstWrite < 0 || passIndex < firstWrite)
                        throw new InvalidOperationException($"'{pass.name}' reads {m_Resources.GetResourceName(handle)} before any pass writes it.");
                }
            }
        }

        private void ValidateAttachments(IRGPass pass, int passIndex)
        {
            if (pass.colorBufferMaxIndex > 0 && !pass.depthBufferHandle.IsValid())
                throw new InvalidOperationException($"'{pass.name}' sets multiple color attachments without a depth buffer.");
            int width = 0, height = 0, samples = 0;
            bool sized = false;
            if (pass.depthBufferHandle.IsValid())
            {
                if (!TryAttachmentSize(pass.depthBufferHandle, out width, out height, out samples))
                    throw new InvalidOperationException($"'{pass.name}' has a depth attachment with no size.");
                sized = true;
                if (pass.depthBufferAction.loadAction == RenderBufferLoadAction.Load)
                    RequireEarlierWrite(pass, passIndex, pass.depthBufferHandle.handle);
            }
            for (int i = 0; i <= pass.colorBufferMaxIndex; ++i)
            {
                if (!pass.colorBuffersHandle[i].IsValid())
                    throw new InvalidOperationException($"'{pass.name}' has a hole in its color attachments at index {i}.");
                if (!TryAttachmentSize(pass.colorBuffersHandle[i], out int colorWidth, out int colorHeight, out int colorSamples))
                    throw new InvalidOperationException($"'{pass.name}' color attachment {i} has no size.");
                if (sized && (colorWidth != width || colorHeight != height || colorSamples != samples))
                    throw new InvalidOperationException($"'{pass.name}' color attachment {i} is {colorWidth}x{colorHeight} x{colorSamples}, which does not match {width}x{height} x{samples}.");
                width = colorWidth;
                height = colorHeight;
                samples = colorSamples;
                sized = true;
                if (pass.colorBufferActions[i].loadAction == RenderBufferLoadAction.Load)
                    RequireEarlierWrite(pass, passIndex, pass.colorBuffersHandle[i].handle);
            }
            for (int i = 0; i <= pass.inputAttachmentMaxIndex; ++i)
            {
                RGTextureHandle inputHandle = pass.inputAttachmentsHandle[i];
                if (!inputHandle.IsValid())
                    throw new InvalidOperationException($"'{pass.name}' has a hole in its input attachments at index {i}.");
                if (!TryAttachmentSize(inputHandle, out int inputWidth, out int inputHeight, out int inputSamples))
                    throw new InvalidOperationException($"'{pass.name}' input attachment {i} has no size.");
                if (sized && (inputWidth != width || inputHeight != height || inputSamples != samples))
                    throw new InvalidOperationException($"'{pass.name}' input attachment {i} is {inputWidth}x{inputHeight} x{inputSamples}, which does not match {width}x{height} x{samples}.");
                width = inputWidth;
                height = inputHeight;
                samples = inputSamples;
                sized = true;
                RequireEarlierWrite(pass, passIndex, inputHandle.handle);
                if (IsDepthTexture(inputHandle))
                    throw new InvalidOperationException($"'{pass.name}' binds depth texture {m_Resources.GetResourceName(inputHandle.handle)} as input attachment {i}; SetInputAttachment supports color attachments only (use ReadTexture for depth).");
                for (int c = 0; c <= pass.colorBufferMaxIndex; ++c)
                {
                    if (SameResource(pass.colorBuffersHandle[c], inputHandle))
                        throw new InvalidOperationException($"'{pass.name}' binds {m_Resources.GetResourceName(inputHandle.handle)} as both color attachment {c} and input attachment {i}.");
                }
            }
        }

        private void RequireEarlierWrite(IRGPass pass, int passIndex, in RGResourceHandle handle)
        {
            if (m_Resources.IsResourceImported(handle))
            {
                return;
            }
            int firstWrite = GetFirstValidWriteIndex(m_ResourcesCompileInfos[handle.iType][handle.index]);
            if (firstWrite < 0 || firstWrite >= passIndex)
                throw new InvalidOperationException($"'{pass.name}' loads {m_Resources.GetResourceName(handle)} but no earlier pass writes it.");
        }

        internal void NoteProfiledPass(IRGPass pass)
        {
            for (int i = 0; i < m_OpenScopes.Count; ++i)
                m_OpenScopes[i].passes.Add(pass);
        }

        internal int BeginProfileRange(ProfilingSampler sampler)
        {
            if (sampler == null)
            {
                return 0;
            }
            RGProfileScope scope = m_ScopePool.Count > 0 ? m_ScopePool.Pop() : new RGProfileScope();
            scope.sampler = sampler;
            scope.qualified = profiles.Resolve(currentFeature, sampler);
            unchecked
            {
                if (++m_NextProfileScopeToken == 0)
                {
                    m_NextProfileScopeToken = 1;
                }
            }
            scope.token = m_NextProfileScopeToken;
            scope.passes.Clear();
            m_ProfileScopes.Add(scope);
            m_OpenScopes.Add(scope);
            return scope.token;
        }

        internal void EndProfileRangeByToken(int token, ProfilingSampler sampler)
        {
            if (token == 0)
            {
                return;
            }
            for (int i = m_OpenScopes.Count - 1; i >= 0; --i)
            {
                if (m_OpenScopes[i].token == token)
                {
                    EndProfileRange(sampler);
                    return;
                }
            }
        }

        private void TruncateProfileScopes(int profileScopeStart, int openProfileScopeStart, int declarationIndexStart)
        {
            for (int i = m_ProfileScopes.Count - 1; i >= profileScopeStart; --i)
            {
                RGProfileScope scope = m_ProfileScopes[i];
                scope.sampler = null;
                scope.qualified = null;
                scope.token = 0;
                scope.passes.Clear();
                m_ScopePool.Push(scope);
                m_ProfileScopes.RemoveAt(i);
            }
            if (openProfileScopeStart < m_OpenScopes.Count)
            {
                m_OpenScopes.RemoveRange(openProfileScopeStart, m_OpenScopes.Count - openProfileScopeStart);
            }
            for (int i = 0; i < m_ProfileScopes.Count; ++i)
            {
                List<IRGPass> passes = m_ProfileScopes[i].passes;
                for (int k = passes.Count - 1; k >= 0; --k)
                {
                    IRGPass pass = passes[k];
                    if (pass.declarationIndex < 0 || pass.declarationIndex >= declarationIndexStart)
                    {
                        passes.RemoveAt(k);
                    }
                }
            }
        }

        // A null sampler (non-development players have none) opened no scope, so it closes none.
        internal void EndProfileRange(ProfilingSampler sampler)
        {
            if (sampler == null || m_OpenScopes.Count == 0)
            {
                return;
            }
            if (m_OpenScopes[m_OpenScopes.Count - 1].sampler != sampler)
                throw new InvalidOperationException("A profiling scope ended out of order.");
            m_OpenScopes.RemoveAt(m_OpenScopes.Count - 1);
        }
    }
}
