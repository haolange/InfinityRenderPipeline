using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;
using UnityEngine.Rendering;

namespace InfinityTech.Rendering.RenderGraph
{
    internal enum ERGDependencyKind : byte
    {
        RAW = 0,
        WAR = 1,
        WAW = 2,
        ScopeEntry = 3,
        OrderedScope = 4,
        SideEffect = 5,
        DeclaredPreGroup = 6
    }

#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
    public enum ERGSchedulingMode : byte
    {
        Default = 0,
        DeclarationOrder = 1,
        ReverseReady = 2,
        DeterministicShuffle = 3
    }
#endif

    internal delegate bool RGCanJoinOpenGroup(RGNativePassGroup group, IRGPass pass);
    internal delegate bool RGIsAttachmentRaster(IRGPass pass);
    internal delegate bool RGTryJoinOpenGroup(RGNativePassGroup group, IRGPass pass);

    // Unified frame-wide dependency DAG and deterministic topological list scheduler.
    // All backing storage is reused across frames with zero steady-state managed allocation (R17).
    internal sealed class RGDependencyGraph
    {
        private const int ResourceTypes = (int)ERGResourceType.Max;

        private int m_PassCount;
        private int m_EdgeCount;
        private int m_TextureCount;
        private bool m_HasTextureAliases;

        private int[] m_Head = Array.Empty<int>();
        private int[] m_InDegree = Array.Empty<int>();
        private int[] m_WorkInDegree = Array.Empty<int>();
        private bool[] m_IsDeclared = Array.Empty<bool>();
        private bool[] m_HasLiveOutgoing = Array.Empty<bool>();
        private int[] m_ConsumerLimit = Array.Empty<int>();
        private int[] m_EffectiveLimitDecl = Array.Empty<int>();
        private int[] m_TopoOrder = Array.Empty<int>();
        private int[] m_ScheduledOrder = Array.Empty<int>();
        private enum EPlacement : byte { Before, Member, After }
        private EPlacement[] m_Placement = Array.Empty<EPlacement>();
        private int[] m_PackedOrder = Array.Empty<int>();
        private int[] m_OldToNew = Array.Empty<int>();
        private bool[] m_FeedsAsync = Array.Empty<bool>();
        private int[] m_PassScope = Array.Empty<int>();
        private int[] m_SubtreeOwner = Array.Empty<int>();

        private int[] m_EdgeFrom = Array.Empty<int>();
        private int[] m_EdgeTo = Array.Empty<int>();
        private int[] m_EdgeNext = Array.Empty<int>();
        private int[] m_EdgeResourceType = Array.Empty<int>();
        private int[] m_EdgeResourceIndex = Array.Empty<int>();
        private ERGDependencyKind[] m_EdgeKind = Array.Empty<ERGDependencyKind>();
        private readonly HashSet<long> m_EdgeSet = new HashSet<long>(256);

        // Per-resource hazard tracking (buffers: logical index; textures: canonical physical slot).
        private int[] m_TexturePhysicalSlot = Array.Empty<int>();
        private readonly Dictionary<RenderTargetIdentifier, int> m_PhysicalIdentityMap = new Dictionary<RenderTargetIdentifier, int>(8);
        private int[][] m_LastWriter = { Array.Empty<int>(), Array.Empty<int>() };
        private List<int>[][] m_ReadersByResource = { Array.Empty<List<int>>(), Array.Empty<List<int>>() };
        private List<int>[][] m_SequencedWriters = { Array.Empty<List<int>>(), Array.Empty<List<int>>() };
        private List<int>[][] m_SequencedReaders = { Array.Empty<List<int>>(), Array.Empty<List<int>>() };
        private List<int>[][] m_DeclaredWriters = { Array.Empty<List<int>>(), Array.Empty<List<int>>() };

        // Per-scope bookkeeping.
        private int[] m_ScopeEntryPass = Array.Empty<int>();
        private int[] m_ScopeStateBarrier = Array.Empty<int>();
        private int[] m_PrevOrderedForParent = Array.Empty<int>();
        private bool[] m_HasIntraScopeOut = Array.Empty<bool>();
        private bool[] m_HasIntraScopeIn = Array.Empty<bool>();
        private readonly List<int> m_ExitFrontier = new List<int>(16);
        private readonly List<int> m_EntryFrontier = new List<int>(16);
        private readonly List<int> m_ScopePasses = new List<int>(32);

        // Transient lifetime pressure tracking for Priority 4 tie-breaking.
        private int[][] m_RemainingLiveUsers = { Array.Empty<int>(), Array.Empty<int>() };
        private int[][] m_UserStamp = { Array.Empty<int>(), Array.Empty<int>() };
        private bool[][] m_ResourceStarted = { Array.Empty<bool>(), Array.Empty<bool>() };
        private int m_CurrentStamp;

        // Ready queue & native render-pass group continuation scratch.
        private readonly List<int> m_Ready = new List<int>(32);
        private readonly RGNativePassGroup m_OpenGroup = new RGNativePassGroup();

        // Cycle extraction scratch (populated only on error).
        private byte[] m_Color = Array.Empty<byte>();
        private int[] m_ParentNode = Array.Empty<int>();
        private int[] m_ParentEdge = Array.Empty<int>();
        private readonly List<int> m_CycleEdges = new List<int>(16);

        internal bool HasTextureAliases => m_HasTextureAliases;
        internal int EdgeCount => m_EdgeCount;

        internal void GetMappedEdge(int edge, out int fromPass, out int toPass, out ERGDependencyKind kind, out int resourceType, out int resourceIndex)
        {
            fromPass = m_OldToNew[m_EdgeFrom[edge]];
            toPass = m_OldToNew[m_EdgeTo[edge]];
            kind = m_EdgeKind[edge];
            resourceType = m_EdgeResourceType[edge];
            resourceIndex = m_EdgeResourceIndex[edge];
        }

        internal int GetCanonicalTextureSlot(int textureIndex)
        {
            return (uint)textureIndex < (uint)m_TextureCount ? m_TexturePhysicalSlot[textureIndex] : textureIndex;
        }

        private static void EnsureInt(ref int[] array, int count, int fillValue = 0)
        {
            if (array.Length < count)
            {
                int next = Mathf.NextPowerOfTwo(Mathf.Max(count, 16));
                int oldLen = array.Length;
                Array.Resize(ref array, next);
                if (fillValue != 0)
                {
                    Array.Fill(array, fillValue, oldLen, next - oldLen);
                }
            }
        }

        private static void EnsureBool(ref bool[] array, int count)
        {
            if (array.Length < count)
            {
                Array.Resize(ref array, Mathf.NextPowerOfTwo(Mathf.Max(count, 16)));
            }
        }

        private static void EnsureByte(ref byte[] array, int count)
        {
            if (array.Length < count)
            {
                Array.Resize(ref array, Mathf.NextPowerOfTwo(Mathf.Max(count, 16)));
            }
        }

        private static void EnsureEdgeCapacity(ref int[] edgeFrom, ref int[] edgeTo, ref int[] edgeNext,
            ref int[] edgeResType, ref int[] edgeResIndex, ref ERGDependencyKind[] edgeKind, int count)
        {
            if (edgeFrom.Length < count)
            {
                int next = Mathf.NextPowerOfTwo(Mathf.Max(count, 64));
                Array.Resize(ref edgeFrom, next);
                Array.Resize(ref edgeTo, next);
                Array.Resize(ref edgeNext, next);
                Array.Resize(ref edgeResType, next);
                Array.Resize(ref edgeResIndex, next);
                Array.Resize(ref edgeKind, next);
            }
        }

        private static void EnsureResourceLists(ref List<int>[] lists, int count)
        {
            if (lists.Length < count)
            {
                int next = Mathf.NextPowerOfTwo(Mathf.Max(count, 16));
                int oldLen = lists.Length;
                Array.Resize(ref lists, next);
                for (int i = oldLen; i < next; ++i)
                {
                    lists[i] = new List<int>(4);
                }
            }
        }

        private void ResetBuffers(int passCount, int bufferCount, int textureCount, int scopeCount)
        {
            m_PassCount = passCount;
            m_EdgeCount = 0;
            m_TextureCount = textureCount;
            m_HasTextureAliases = false;
            m_EdgeSet.Clear();

            EnsureInt(ref m_Head, passCount, -1);
            EnsureInt(ref m_InDegree, passCount);
            EnsureInt(ref m_WorkInDegree, passCount);
            EnsureBool(ref m_IsDeclared, passCount);
            EnsureBool(ref m_HasLiveOutgoing, passCount);
            EnsureInt(ref m_ConsumerLimit, passCount, -1);
            EnsureInt(ref m_EffectiveLimitDecl, passCount, -1);
            EnsureInt(ref m_TopoOrder, passCount);
            EnsureInt(ref m_ScheduledOrder, passCount);
            EnsureInt(ref m_OldToNew, passCount);
            EnsureInt(ref m_PackedOrder, passCount);
            if (m_Placement.Length < passCount)
            {
                Array.Resize(ref m_Placement, m_PackedOrder.Length);
            }
            EnsureBool(ref m_FeedsAsync, passCount);
            EnsureInt(ref m_PassScope, passCount);
            EnsureInt(ref m_SubtreeOwner, passCount);
            EnsureBool(ref m_HasIntraScopeOut, passCount);
            EnsureBool(ref m_HasIntraScopeIn, passCount);

            Array.Fill(m_Head, -1, 0, passCount);
            Array.Clear(m_InDegree, 0, passCount);
            Array.Clear(m_IsDeclared, 0, passCount);
            Array.Clear(m_HasLiveOutgoing, 0, passCount);
            Array.Fill(m_ConsumerLimit, -1, 0, passCount);
            Array.Fill(m_EffectiveLimitDecl, -1, 0, passCount);
            Array.Clear(m_FeedsAsync, 0, passCount);

            EnsureInt(ref m_TexturePhysicalSlot, textureCount);

            for (int type = 0; type < ResourceTypes; ++type)
            {
                int count = type == 0 ? bufferCount : textureCount;
                EnsureInt(ref m_LastWriter[type], count, -1);
                Array.Fill(m_LastWriter[type], -1, 0, count);
                EnsureResourceLists(ref m_ReadersByResource[type], count);
                EnsureResourceLists(ref m_SequencedWriters[type], count);
                EnsureResourceLists(ref m_SequencedReaders[type], count);
                EnsureResourceLists(ref m_DeclaredWriters[type], count);
                for (int i = 0; i < count; ++i)
                {
                    m_ReadersByResource[type][i].Clear();
                    m_SequencedWriters[type][i].Clear();
                    m_SequencedReaders[type][i].Clear();
                    m_DeclaredWriters[type][i].Clear();
                }
                EnsureInt(ref m_RemainingLiveUsers[type], count);
                EnsureInt(ref m_UserStamp[type], count);
                EnsureBool(ref m_ResourceStarted[type], count);
                Array.Clear(m_ResourceStarted[type], 0, count);
            }

            EnsureInt(ref m_ScopeEntryPass, scopeCount, -1);
            EnsureInt(ref m_ScopeStateBarrier, scopeCount, -1);
            EnsureInt(ref m_PrevOrderedForParent, scopeCount + 1, -1);
            Array.Fill(m_ScopeEntryPass, -1, 0, scopeCount);
            Array.Fill(m_ScopeStateBarrier, -1, 0, scopeCount);
            Array.Fill(m_PrevOrderedForParent, -1, 0, scopeCount + 1);
        }

        private void AddEdge(int from, int to, ERGDependencyKind kind, int resourceType = -1, int resourceIndex = -1)
        {
            if (from == to)
            {
                return;
            }
            long key = ((long)from << 32) | (uint)to;
            if (!m_EdgeSet.Add(key))
            {
                return;
            }
            int edge = m_EdgeCount++;
            EnsureEdgeCapacity(ref m_EdgeFrom, ref m_EdgeTo, ref m_EdgeNext, ref m_EdgeResourceType, ref m_EdgeResourceIndex, ref m_EdgeKind, m_EdgeCount);
            m_EdgeFrom[edge] = from;
            m_EdgeTo[edge] = to;
            m_EdgeNext[edge] = m_Head[from];
            m_EdgeResourceType[edge] = resourceType;
            m_EdgeResourceIndex[edge] = resourceIndex;
            m_EdgeKind[edge] = kind;
            m_Head[from] = edge;
            m_InDegree[to]++;
        }

        private int ResourceSlot(int type, int index)
        {
            return type == (int)ERGResourceType.Texture ? m_TexturePhysicalSlot[index] : index;
        }

        private void BuildPhysicalTextureSlots(RGResourceFactory resources, int textureCount)
        {
            m_PhysicalIdentityMap.Clear();
            for (int i = 0; i < textureCount; ++i)
            {
                int slot = resources.GetPhysicalTextureIndex(i);
                if (resources.TryGetPhysicalTextureIdentity(i, out RenderTargetIdentifier identity))
                {
                    if (m_PhysicalIdentityMap.TryGetValue(identity, out int existingSlot))
                    {
                        slot = existingSlot;
                    }
                    else
                    {
                        m_PhysicalIdentityMap.Add(identity, slot);
                    }
                }
                m_TexturePhysicalSlot[i] = slot;
                if (slot != i)
                {
                    m_HasTextureAliases = true;
                }
            }
        }

        private static bool ContainsInt(List<int> list, int value)
        {
            for (int i = 0; i < list.Count; ++i)
            {
                if (list[i] == value)
                {
                    return true;
                }
            }
            return false;
        }

        private static void AddUnique(List<int> list, int value)
        {
            if (!ContainsInt(list, value))
            {
                list.Add(value);
            }
        }

        internal void Build(List<IRGPass> passes, int sequencedCount, RGResourceFactory resources,
            List<RGScopeRecord> scopeRecords, int[] provisionalGroupStart)
        {
            int passCount = passes.Count;
            int bufferCount = resources.GetResourceCount((int)ERGResourceType.Buffer);
            int textureCount = resources.GetResourceCount((int)ERGResourceType.Texture);
            int scopeCount = scopeRecords.Count;

            ResetBuffers(passCount, bufferCount, textureCount, scopeCount);
            if (passCount == 0)
            {
                return;
            }

            BuildPhysicalTextureSlots(resources, textureCount);

            for (int p = 0; p < passCount; ++p)
            {
                m_PassScope[p] = passes[p].scopeId;
                m_IsDeclared[p] = p >= sequencedCount;
            }

            BuildSequencedHazardEdges(passes, sequencedCount);
            BuildDeclaredPassEdges(passes, sequencedCount, passCount, provisionalGroupStart);
            BuildScopeAndSideEffectEdges(passes, sequencedCount, passCount, scopeRecords);
            VerifyAcyclic(passes, resources);
        }

        private void BuildSequencedHazardEdges(List<IRGPass> passes, int sequencedCount)
        {
            for (int p = 0; p < sequencedCount; ++p)
            {
                IRGPass pass = passes[p];
                for (int type = 0; type < ResourceTypes; ++type)
                {
                    // Process reads before writes so a read-modify-write pass depends on the prior version without self-loops.
                    List<RGResourceHandle> reads = pass.resourceReadLists[type];
                    for (int r = 0; r < reads.Count; ++r)
                    {
                        int resIndex = reads[r].index;
                        int slot = ResourceSlot(type, resIndex);
                        int lastWriter = m_LastWriter[type][slot];
                        if (lastWriter >= 0 && lastWriter != p)
                        {
                            AddEdge(lastWriter, p, ERGDependencyKind.RAW, type, resIndex);
                        }
                        AddUnique(m_ReadersByResource[type][slot], p);
                        AddUnique(m_SequencedReaders[type][slot], p);
                    }

                    List<RGResourceHandle> writes = pass.resourceWriteLists[type];
                    for (int w = 0; w < writes.Count; ++w)
                    {
                        int resIndex = writes[w].index;
                        int slot = ResourceSlot(type, resIndex);
                        List<int> readers = m_ReadersByResource[type][slot];
                        for (int i = 0; i < readers.Count; ++i)
                        {
                            int reader = readers[i];
                            if (reader != p)
                            {
                                AddEdge(reader, p, ERGDependencyKind.WAR, type, resIndex);
                            }
                        }
                        int lastWriter = m_LastWriter[type][slot];
                        if (lastWriter >= 0 && lastWriter != p)
                        {
                            AddEdge(lastWriter, p, ERGDependencyKind.WAW, type, resIndex);
                        }
                        m_LastWriter[type][slot] = p;
                        readers.Clear();
                        AddUnique(m_SequencedWriters[type][slot], p);
                    }
                }
            }
        }

        private void BuildDeclaredPassEdges(List<IRGPass> passes, int sequencedCount, int passCount, int[] provisionalGroupStart)
        {
            if (sequencedCount >= passCount)
            {
                return;
            }

            // Index declared writers first so declared-to-declared RAW/WAW edges work regardless of creation order.
            for (int d = sequencedCount; d < passCount; ++d)
            {
                IRGPass pass = passes[d];
                for (int type = 0; type < ResourceTypes; ++type)
                {
                    List<RGResourceHandle> writes = pass.resourceWriteLists[type];
                    for (int w = 0; w < writes.Count; ++w)
                    {
                        int slot = ResourceSlot(type, writes[w].index);
                        AddUnique(m_DeclaredWriters[type][slot], d);
                    }
                }
            }

            for (int d = sequencedCount; d < passCount; ++d)
            {
                IRGPass pass = passes[d];
                int earliestConsumer = -1;
                int preGroupResourceType = -1;
                int preGroupResourceIndex = -1;

                for (int type = 0; type < ResourceTypes; ++type)
                {
                    List<RGResourceHandle> writes = pass.resourceWriteLists[type];
                    for (int w = 0; w < writes.Count; ++w)
                    {
                        int resIndex = writes[w].index;
                        int slot = ResourceSlot(type, resIndex);
                        List<int> seqReaders = m_SequencedReaders[type][slot];
                        for (int i = 0; i < seqReaders.Count; ++i)
                        {
                            int consumer = seqReaders[i];
                            if (earliestConsumer < 0 || consumer < earliestConsumer)
                            {
                                earliestConsumer = consumer;
                                preGroupResourceType = type;
                                preGroupResourceIndex = resIndex;
                            }
                            AddEdge(d, consumer, ERGDependencyKind.RAW, type, resIndex);
                        }
                    }
                }

                int limit = -1;
                if (earliestConsumer >= 0)
                {
                    limit = provisionalGroupStart[earliestConsumer];
                    if (limit < 0)
                    {
                        limit = earliestConsumer;
                    }
                    m_ConsumerLimit[d] = limit;
                    if (limit != earliestConsumer)
                    {
                        AddEdge(d, limit, ERGDependencyKind.DeclaredPreGroup, preGroupResourceType, preGroupResourceIndex);
                    }
                }

                // Wire declared writers against sequenced writers of the same resource slot.
                for (int type = 0; type < ResourceTypes; ++type)
                {
                    List<RGResourceHandle> writes = pass.resourceWriteLists[type];
                    for (int w = 0; w < writes.Count; ++w)
                    {
                        int resIndex = writes[w].index;
                        int slot = ResourceSlot(type, resIndex);
                        List<int> seqWriters = m_SequencedWriters[type][slot];
                        if (limit >= 0)
                        {
                            for (int i = 0; i < seqWriters.Count; ++i)
                            {
                                int writer = seqWriters[i];
                                if (writer < limit)
                                {
                                    AddEdge(writer, d, ERGDependencyKind.WAW, type, resIndex);
                                }
                                else
                                {
                                    AddEdge(d, writer, ERGDependencyKind.WAW, type, resIndex);
                                }
                            }
                        }
                        List<int> declWriters = m_DeclaredWriters[type][slot];
                        for (int i = 0; i < declWriters.Count; ++i)
                        {
                            int other = declWriters[i];
                            if (other < d)
                            {
                                AddEdge(other, d, ERGDependencyKind.WAW, type, resIndex);
                            }
                        }
                    }
                }

                // Wire declared reads against sequenced and declared writers.
                for (int type = 0; type < ResourceTypes; ++type)
                {
                    List<RGResourceHandle> reads = pass.resourceReadLists[type];
                    for (int r = 0; r < reads.Count; ++r)
                    {
                        int resIndex = reads[r].index;
                        int slot = ResourceSlot(type, resIndex);
                        List<int> seqWriters = m_SequencedWriters[type][slot];
                        if (limit >= 0)
                        {
                            int latestBefore = -1;
                            for (int i = 0; i < seqWriters.Count; ++i)
                            {
                                int writer = seqWriters[i];
                                if (writer < limit && writer > latestBefore)
                                {
                                    latestBefore = writer;
                                }
                            }
                            if (latestBefore >= 0)
                            {
                                AddEdge(latestBefore, d, ERGDependencyKind.RAW, type, resIndex);
                                for (int i = 0; i < seqWriters.Count; ++i)
                                {
                                    int writer = seqWriters[i];
                                    if (writer >= limit)
                                    {
                                        AddEdge(d, writer, ERGDependencyKind.WAR, type, resIndex);
                                    }
                                }
                            }
                            else
                            {
                                // Input is only written inside or after the consumer's native group; RAW closes the cycle.
                                for (int i = 0; i < seqWriters.Count; ++i)
                                {
                                    AddEdge(seqWriters[i], d, ERGDependencyKind.RAW, type, resIndex);
                                }
                            }
                        }
                        else if (seqWriters.Count > 0)
                        {
                            AddEdge(seqWriters[seqWriters.Count - 1], d, ERGDependencyKind.RAW, type, resIndex);
                        }

                        List<int> declWriters = m_DeclaredWriters[type][slot];
                        for (int i = 0; i < declWriters.Count; ++i)
                        {
                            int other = declWriters[i];
                            if (other != d)
                            {
                                AddEdge(other, d, ERGDependencyKind.RAW, type, resIndex);
                            }
                        }
                    }
                }
            }
        }

        private void BuildScopeAndSideEffectEdges(List<IRGPass> passes, int sequencedCount, int passCount,
            List<RGScopeRecord> scopeRecords)
        {
            int scopeCount = scopeRecords.Count;

            // Identify each scope's entry barrier (explicitly marked or pre-graphics execute hook).
            for (int p = 0; p < sequencedCount; ++p)
            {
                IRGPass pass = passes[p];
                int scopeId = pass.scopeId;
                if ((uint)scopeId < (uint)scopeCount && m_ScopeEntryPass[scopeId] < 0
                    && (pass.isScopeEntryBarrier || pass.hasBeforeGraphicsExecute))
                {
                    m_ScopeEntryPass[scopeId] = p;
                }
            }

            // Every pass in scope S waits on scope S's entry barrier (if any).
            // A child scope's entry barrier (or passes if it has none) also waits on its parent scope's entry barrier,
            // so root FramePreamble uploads precede Camera scopes while leaving non-preamble FrameScope work data-dependent.
            for (int p = 0; p < passCount; ++p)
            {
                int scopeId = passes[p].scopeId;
                if ((uint)scopeId >= (uint)scopeCount)
                {
                    continue;
                }
                int entry = m_ScopeEntryPass[scopeId];
                if (entry >= 0 && p != entry)
                {
                    AddEdge(entry, p, ERGDependencyKind.ScopeEntry);
                }
                int parent = scopeRecords[scopeId].parentScopeId.value;
                if (parent >= 0 && parent < scopeCount)
                {
                    int parentEntry = m_ScopeEntryPass[parent];
                    if (parentEntry >= 0 && (entry < 0 || p == entry))
                    {
                        AddEdge(parentEntry, p, ERGDependencyKind.ScopeEntry);
                    }
                }
            }

            // Rolling side-effect barrier chain per scope for global-state-mutating passes.
            for (int p = 0; p < sequencedCount; ++p)
            {
                IRGPass pass = passes[p];
                int scopeId = pass.scopeId;
                if ((uint)scopeId >= (uint)scopeCount)
                {
                    continue;
                }
                int prevBarrier = m_ScopeStateBarrier[scopeId];
                if (pass.hasStateBarrier)
                {
                    for (int prev = prevBarrier >= 0 ? prevBarrier : 0; prev < p; ++prev)
                    {
                        if (passes[prev].scopeId == scopeId)
                        {
                            AddEdge(prev, p, ERGDependencyKind.SideEffect);
                        }
                    }
                    m_ScopeStateBarrier[scopeId] = p;
                }
                else if (prevBarrier >= 0)
                {
                    AddEdge(prevBarrier, p, ERGDependencyKind.SideEffect);
                }
            }

            // OrderedScope boundaries serialize sibling ordered scopes (exit frontier of prior -> entry of next).
            for (int scopeId = 1; scopeId < scopeCount; ++scopeId)
            {
                RGScopeRecord scope = scopeRecords[scopeId];
                if (scope.discarded || scope.boundary != ERGSchedulingBoundary.OrderedScope)
                {
                    continue;
                }
                m_ScopePasses.Clear();
                for (int p = 0; p < passCount; ++p)
                {
                    if (IsInScopeSubtree(passes[p].scopeId, scopeId, scopeRecords))
                    {
                        m_ScopePasses.Add(p);
                    }
                }
                if (m_ScopePasses.Count == 0)
                {
                    continue;
                }
                int parentKey = scope.parentScopeId.value + 1;
                int prevOrdered = m_PrevOrderedForParent[parentKey];
                if (prevOrdered >= 0)
                {
                    LinkOrderedScopes(passes, prevOrdered, scopeId, scopeRecords, passCount);
                }
                m_PrevOrderedForParent[parentKey] = scopeId;
            }
        }

        private static bool IsInScopeSubtree(int passScopeId, int targetScopeId, List<RGScopeRecord> scopeRecords)
        {
            int cursor = passScopeId;
            while (cursor >= 0 && cursor < scopeRecords.Count)
            {
                if (cursor == targetScopeId)
                {
                    return true;
                }
                if (cursor == 0)
                {
                    break;
                }
                cursor = scopeRecords[cursor].parentScopeId.value;
            }
            return false;
        }

        private void LinkOrderedScopes(List<IRGPass> passes, int prevScopeId, int nextScopeId,
            List<RGScopeRecord> scopeRecords, int passCount)
        {
            m_ExitFrontier.Clear();
            m_EntryFrontier.Clear();

            for (int p = 0; p < passCount; ++p)
            {
                int owner = IsInScopeSubtree(passes[p].scopeId, prevScopeId, scopeRecords)
                    ? prevScopeId
                    : IsInScopeSubtree(passes[p].scopeId, nextScopeId, scopeRecords)
                        ? nextScopeId
                        : -1;
                m_SubtreeOwner[p] = owner;
                m_HasIntraScopeOut[p] = false;
                m_HasIntraScopeIn[p] = false;
            }

            for (int u = 0; u < passCount; ++u)
            {
                int ownerU = m_SubtreeOwner[u];
                if (ownerU < 0)
                {
                    continue;
                }
                for (int edge = m_Head[u]; edge >= 0; edge = m_EdgeNext[edge])
                {
                    int v = m_EdgeTo[edge];
                    if (m_SubtreeOwner[v] == ownerU)
                    {
                        m_HasIntraScopeOut[u] = true;
                        m_HasIntraScopeIn[v] = true;
                    }
                }
            }

            for (int p = 0; p < passCount; ++p)
            {
                int owner = m_SubtreeOwner[p];
                if (owner == prevScopeId && !m_HasIntraScopeOut[p])
                {
                    m_ExitFrontier.Add(p);
                }
                else if (owner == nextScopeId && !m_HasIntraScopeIn[p])
                {
                    m_EntryFrontier.Add(p);
                }
            }

            int nextEntry = m_ScopeEntryPass[nextScopeId];
            if (nextEntry >= 0)
            {
                m_EntryFrontier.Clear();
                m_EntryFrontier.Add(nextEntry);
            }

            for (int i = 0; i < m_ExitFrontier.Count; ++i)
            {
                int from = m_ExitFrontier[i];
                for (int j = 0; j < m_EntryFrontier.Count; ++j)
                {
                    AddEdge(from, m_EntryFrontier[j], ERGDependencyKind.OrderedScope);
                }
            }
        }

        private void VerifyAcyclic(List<IRGPass> passes, RGResourceFactory resources)
        {
            Array.Copy(m_InDegree, m_WorkInDegree, m_PassCount);
            int write = 0;
            for (int p = 0; p < m_PassCount; ++p)
            {
                if (m_WorkInDegree[p] == 0)
                {
                    m_TopoOrder[write++] = p;
                }
            }
            int read = 0;
            while (read < write)
            {
                int u = m_TopoOrder[read++];
                for (int edge = m_Head[u]; edge >= 0; edge = m_EdgeNext[edge])
                {
                    int v = m_EdgeTo[edge];
                    if (--m_WorkInDegree[v] == 0)
                    {
                        m_TopoOrder[write++] = v;
                    }
                }
            }
            if (write < m_PassCount)
            {
                throw BuildCycleException(passes, resources);
            }
        }

        private InvalidOperationException BuildCycleException(List<IRGPass> passes, RGResourceFactory resources)
        {
            EnsureByte(ref m_Color, m_PassCount);
            EnsureInt(ref m_ParentNode, m_PassCount, -1);
            EnsureInt(ref m_ParentEdge, m_PassCount, -1);
            Array.Clear(m_Color, 0, m_PassCount);
            Array.Fill(m_ParentNode, -1, 0, m_PassCount);
            Array.Fill(m_ParentEdge, -1, 0, m_PassCount);
            m_CycleEdges.Clear();

            for (int start = 0; start < m_PassCount; ++start)
            {
                if (m_Color[start] == 0 && FindCycleDfs(start))
                {
                    break;
                }
            }

            var message = new StringBuilder();
            message.Append("Render graph dependency cycle: ");
            if (m_CycleEdges.Count > 0)
            {
                for (int i = m_CycleEdges.Count - 1; i >= 0; --i)
                {
                    int edge = m_CycleEdges[i];
                    int from = m_EdgeFrom[edge];
                    if (i == m_CycleEdges.Count - 1)
                    {
                        message.Append('\'').Append(PassLabel(passes[from])).Append('\'');
                    }
                    message.Append(" --(").Append(EdgeLabel(edge, resources)).Append(")--> '")
                        .Append(PassLabel(passes[m_EdgeTo[edge]])).Append('\'');
                }
            }
            else
            {
                message.Append("unresolved cycle");
            }
            message.Append('.');
            return new InvalidOperationException(message.ToString());
        }

        private bool FindCycleDfs(int u)
        {
            m_Color[u] = 1;
            for (int edge = m_Head[u]; edge >= 0; edge = m_EdgeNext[edge])
            {
                int v = m_EdgeTo[edge];
                if (m_Color[v] == 1)
                {
                    m_CycleEdges.Add(edge);
                    int cursor = u;
                    while (cursor != v && cursor >= 0)
                    {
                        int backEdge = m_ParentEdge[cursor];
                        if (backEdge < 0)
                        {
                            break;
                        }
                        m_CycleEdges.Add(backEdge);
                        cursor = m_ParentNode[cursor];
                    }
                    return true;
                }
                if (m_Color[v] == 0)
                {
                    m_ParentNode[v] = u;
                    m_ParentEdge[v] = edge;
                    if (FindCycleDfs(v))
                    {
                        return true;
                    }
                }
            }
            m_Color[u] = 2;
            return false;
        }

        private static string PassLabel(IRGPass pass) => string.IsNullOrEmpty(pass.name) ? "unnamed pass" : pass.name;

        private string EdgeLabel(int edge, RGResourceFactory resources)
        {
            int resType = m_EdgeResourceType[edge];
            int resIndex = m_EdgeResourceIndex[edge];
            if (resType >= 0 && resIndex >= 0)
            {
                return resources.GetResourceName(resources.LiveHandle((ERGResourceType)resType, resIndex));
            }
            return m_EdgeKind[edge].ToString();
        }

        internal int[] Schedule(List<IRGPass> passes, DynamicArray<RGPassCompileInfo> passInfos, RGResourceFactory resources,
            List<RGScopeRecord> scopes, List<RGNativePassGroup> groups, bool asyncComputeSupported,
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
            ERGSchedulingMode mode, uint seed,
#endif
            RGIsAttachmentRaster isAttachmentRaster, RGCanJoinOpenGroup canJoinOpenGroup, RGTryJoinOpenGroup tryJoinOpenGroup)
        {
            int passCount = m_PassCount;
            if (passCount == 0)
            {
                return m_ScheduledOrder;
            }

            ComputeEffectiveLimitDecl(passes);
            if (asyncComputeSupported)
            {
                ComputeFeedsAsync(passInfos);
                ComputeRemainingLiveUsers(passes, passInfos, resources);
            }

            ComputeHasLiveOutgoing(passInfos);

            Array.Copy(m_InDegree, m_WorkInDegree, passCount);
            m_Ready.Clear();
            for (int p = 0; p < passCount; ++p)
            {
                if (m_WorkInDegree[p] == 0)
                {
                    m_Ready.Add(p);
                }
            }

            m_OpenGroup.Clear();
            int openGroupScope = -1;
            int scheduled = 0;

            while (m_Ready.Count > 0)
            {
                int readySlot = SelectNextReady(passes, passInfos, resources, asyncComputeSupported,
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
                    mode, seed, scheduled,
#endif
                    openGroupScope, isAttachmentRaster, canJoinOpenGroup);

                int chosen = m_Ready[readySlot];
                int lastReady = m_Ready.Count - 1;
                m_Ready[readySlot] = m_Ready[lastReady];
                m_Ready.RemoveAt(lastReady);

                m_ScheduledOrder[scheduled++] = chosen;

                bool culled = passInfos[chosen].culled;
                if (!culled)
                {
                    IRGPass chosenPass = passes[chosen];
                    if (isAttachmentRaster(chosenPass))
                    {
                        bool joined = m_OpenGroup.joinedPasses.Count > 0
                            && chosenPass.scopeId == openGroupScope
                            && tryJoinOpenGroup(m_OpenGroup, chosenPass);
                        if (!joined)
                        {
                            m_OpenGroup.Clear();
                            openGroupScope = chosenPass.scopeId;
                            if (!tryJoinOpenGroup(m_OpenGroup, chosenPass))
                            {
                                m_OpenGroup.Clear();
                                openGroupScope = -1;
                            }
                        }
                    }
                    else
                    {
                        m_OpenGroup.Clear();
                        openGroupScope = -1;
                    }

                    if (asyncComputeSupported)
                    {
                        ConsumeLiveUsers(chosenPass, resources);
                    }
                }

                for (int edge = m_Head[chosen]; edge >= 0; edge = m_EdgeNext[edge])
                {
                    int next = m_EdgeTo[edge];
                    if (--m_WorkInDegree[next] == 0)
                    {
                        m_Ready.Add(next);
                    }
                }
            }

            if (scheduled != passCount)
            {
                throw BuildCycleException(passes, resources);
            }

            for (int i = 0; i < passCount; ++i)
            {
                m_OldToNew[m_ScheduledOrder[i]] = i;
            }

#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
            if (mode != ERGSchedulingMode.Default)
            {
                return m_ScheduledOrder;
            }
#endif
            PackSchedulingUnits(scopes, groups, passInfos);
            return m_ScheduledOrder;
        }

        // Refine the async-prioritized topological order before lifetime, fence and segment planning.
        // An ordered subtree is one scheduling unit. Inside it, use the same attachment compatibility
        // as declared-producer placement, including graphs with no declared producers.
        private void PackSchedulingUnits(List<RGScopeRecord> scopes, List<RGNativePassGroup> groups,
            DynamicArray<RGPassCompileInfo> passInfos)
        {
            for (int scope = 1; scope < scopes.Count; ++scope)
            {
                if (scopes[scope].discarded || scopes[scope].boundary != ERGSchedulingBoundary.OrderedScope)
                {
                    continue;
                }
                m_ScopePasses.Clear();
                for (int pass = 0; pass < m_PassCount; ++pass)
                {
                    if (!passInfos[pass].culled && IsInScopeSubtree(m_PassScope[pass], scope, scopes))
                    {
                        m_ScopePasses.Add(pass);
                    }
                }
                PackUnit(m_ScopePasses);
            }

            foreach (RGNativePassGroup group in groups)
            {
                if (group.joinedPasses.Count < 2)
                {
                    continue;
                }
                m_ScopePasses.Clear();
                foreach (IRGPass pass in group.joinedPasses)
                {
                    if (!passInfos[pass.index].culled)
                    {
                        m_ScopePasses.Add(pass.index);
                    }
                }
                PackUnit(m_ScopePasses);
            }
        }

        private void PackUnit(List<int> members)
        {
            if (members.Count < 2)
            {
                return;
            }
            int first = m_PassCount;
            int last = -1;
            foreach (int pass in members)
            {
                first = Math.Min(first, m_OldToNew[pass]);
                last = Math.Max(last, m_OldToNew[pass]);
            }
            int length = last - first + 1;
            if (length == members.Count)
            {
                return;
            }

            // In topological order the complement of the descendants is predecessor-closed.
            // This includes every external input chain, even for the last subpass. Keep that
            // prefix (including independent ready work) ahead of the uninterrupted unit.
            Array.Clear(m_Placement, first, length);
            foreach (int pass in members)
            {
                m_Placement[m_OldToNew[pass]] = EPlacement.Member;
            }
            int afterCount = 0;
            for (int position = first; position <= last; ++position)
            {
                EPlacement placement = m_Placement[position];
                if (placement == EPlacement.Before)
                {
                    continue;
                }
                for (int edge = m_Head[m_ScheduledOrder[position]]; edge >= 0; edge = m_EdgeNext[edge])
                {
                    int target = m_OldToNew[m_EdgeTo[edge]];
                    if (target > last || m_Placement[target] == EPlacement.After)
                    {
                        continue;
                    }
                    if (m_Placement[target] == EPlacement.Member)
                    {
                        // An external path back into this unit forbids contraction.
                        if (placement == EPlacement.After)
                        {
                            return;
                        }
                        continue;
                    }
                    m_Placement[target] = EPlacement.After;
                    ++afterCount;
                }
            }

            // Stable within each partition: preserve hoisting, subpass order and queue affinity.
            int before = first;
            int after = last + 1 - afterCount;
            int member = after - members.Count;
            for (int position = first; position <= last; ++position)
            {
                int pass = m_ScheduledOrder[position];
                int destination = m_Placement[position] switch
                {
                    EPlacement.Member => member++,
                    EPlacement.After => after++,
                    _ => before++
                };
                m_PackedOrder[destination] = pass;
                m_OldToNew[pass] = destination;
            }
            Array.Copy(m_PackedOrder, first, m_ScheduledOrder, first, length);
        }

        private void ComputeHasLiveOutgoing(DynamicArray<RGPassCompileInfo> passInfos)
        {
            for (int u = 0; u < m_PassCount; ++u)
            {
                bool hasLive = false;
                for (int edge = m_Head[u]; edge >= 0; edge = m_EdgeNext[edge])
                {
                    if (!passInfos[m_EdgeTo[edge]].culled)
                    {
                        hasLive = true;
                        break;
                    }
                }
                m_HasLiveOutgoing[u] = hasLive;
            }
        }

        private void ComputeEffectiveLimitDecl(List<IRGPass> passes)
        {
            for (int p = 0; p < m_PassCount; ++p)
            {
                if (!m_IsDeclared[p])
                {
                    m_EffectiveLimitDecl[p] = passes[p].declarationIndex;
                }
                else
                {
                    int limit = m_ConsumerLimit[p];
                    m_EffectiveLimitDecl[p] = limit >= 0 ? passes[limit].declarationIndex : -1;
                }
            }

            for (int i = m_PassCount - 1; i >= 0; --i)
            {
                int u = m_TopoOrder[i];
                if (!m_IsDeclared[u])
                {
                    continue;
                }
                int best = m_EffectiveLimitDecl[u];
                for (int edge = m_Head[u]; edge >= 0; edge = m_EdgeNext[edge])
                {
                    int v = m_EdgeTo[edge];
                    if (!m_IsDeclared[v])
                    {
                        continue;
                    }
                    int limitV = m_EffectiveLimitDecl[v];
                    if (limitV >= 0 && (best < 0 || limitV < best))
                    {
                        best = limitV;
                    }
                }
                m_EffectiveLimitDecl[u] = best;
            }
        }

        private void ComputeFeedsAsync(DynamicArray<RGPassCompileInfo> passInfos)
        {
            for (int p = 0; p < m_PassCount; ++p)
            {
                ref RGPassCompileInfo info = ref passInfos[p];
                m_FeedsAsync[p] = !info.culled && info.enableAsyncCompute;
            }

            for (int i = m_PassCount - 1; i >= 0; --i)
            {
                int u = m_TopoOrder[i];
                if (m_FeedsAsync[u])
                {
                    continue;
                }
                int scopeU = m_PassScope[u];
                for (int edge = m_Head[u]; edge >= 0; edge = m_EdgeNext[edge])
                {
                    if (m_EdgeKind[edge] == ERGDependencyKind.OrderedScope)
                    {
                        continue;
                    }
                    int v = m_EdgeTo[edge];
                    if (m_PassScope[v] == scopeU && m_FeedsAsync[v])
                    {
                        m_FeedsAsync[u] = true;
                        break;
                    }
                }
            }
        }

        private void ComputeRemainingLiveUsers(List<IRGPass> passes, DynamicArray<RGPassCompileInfo> passInfos, RGResourceFactory resources)
        {
            for (int type = 0; type < ResourceTypes; ++type)
            {
                int count = resources.GetResourceCount(type);
                Array.Clear(m_RemainingLiveUsers[type], 0, count);
                Array.Clear(m_UserStamp[type], 0, count);
            }

            for (int p = 0; p < m_PassCount; ++p)
            {
                if (passInfos[p].culled)
                {
                    continue;
                }
                int stamp = NextStamp();
                IRGPass pass = passes[p];
                for (int type = 0; type < ResourceTypes; ++type)
                {
                    CountResourceUses(pass.resourceReadLists[type], type, stamp, resources);
                    CountResourceUses(pass.resourceWriteLists[type], type, stamp, resources);
                }
            }
        }

        private int NextStamp()
        {
            if (++m_CurrentStamp == int.MaxValue)
            {
                m_CurrentStamp = 1;
                for (int type = 0; type < ResourceTypes; ++type)
                {
                    Array.Clear(m_UserStamp[type], 0, m_UserStamp[type].Length);
                }
            }
            return m_CurrentStamp;
        }

        private void CountResourceUses(List<RGResourceHandle> list, int type, int stamp, RGResourceFactory resources)
        {
            for (int i = 0; i < list.Count; ++i)
            {
                RGResourceHandle handle = list[i];
                if (resources.IsResourceImported(handle))
                {
                    continue;
                }
                if (m_UserStamp[type][handle.index] != stamp)
                {
                    m_UserStamp[type][handle.index] = stamp;
                    m_RemainingLiveUsers[type][handle.index]++;
                }
            }
        }

        private void ConsumeLiveUsers(IRGPass pass, RGResourceFactory resources)
        {
            int stamp = NextStamp();
            for (int type = 0; type < ResourceTypes; ++type)
            {
                DecrementResourceUses(pass.resourceReadLists[type], type, stamp, resources);
                DecrementResourceUses(pass.resourceWriteLists[type], type, stamp, resources);
            }
        }

        private void DecrementResourceUses(List<RGResourceHandle> list, int type, int stamp, RGResourceFactory resources)
        {
            for (int i = 0; i < list.Count; ++i)
            {
                RGResourceHandle handle = list[i];
                if (resources.IsResourceImported(handle))
                {
                    continue;
                }
                if (m_UserStamp[type][handle.index] != stamp)
                {
                    m_UserStamp[type][handle.index] = stamp;
                    m_ResourceStarted[type][handle.index] = true;
                    m_RemainingLiveUsers[type][handle.index]--;
                }
            }
        }

        private int CountFreedTransients(IRGPass pass, RGResourceFactory resources)
        {
            int stamp = NextStamp();
            int freed = 0;
            for (int type = 0; type < ResourceTypes; ++type)
            {
                freed += CountFreedInList(pass.resourceReadLists[type], type, stamp, resources);
                freed += CountFreedInList(pass.resourceWriteLists[type], type, stamp, resources);
            }
            return freed;
        }

        private int CountFreedInList(List<RGResourceHandle> list, int type, int stamp, RGResourceFactory resources)
        {
            int freed = 0;
            for (int i = 0; i < list.Count; ++i)
            {
                RGResourceHandle handle = list[i];
                if (resources.IsResourceImported(handle))
                {
                    continue;
                }
                if (m_UserStamp[type][handle.index] != stamp)
                {
                    m_UserStamp[type][handle.index] = stamp;
                    if (m_ResourceStarted[type][handle.index] && m_RemainingLiveUsers[type][handle.index] == 1)
                    {
                        freed++;
                    }
                }
            }
            return freed;
        }

        private int SelectNextReady(List<IRGPass> passes, DynamicArray<RGPassCompileInfo> passInfos, RGResourceFactory resources,
            bool asyncComputeSupported,
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
            ERGSchedulingMode mode, uint seed, int step,
#endif
            int openGroupScope, RGIsAttachmentRaster isAttachmentRaster, RGCanJoinOpenGroup canJoinOpenGroup)
        {
            if (m_Ready.Count == 1)
            {
                return 0;
            }

            // Pop culled passes that feed live passes immediately without disturbing an open native group.
            for (int i = 0; i < m_Ready.Count; ++i)
            {
                int candidate = m_Ready[i];
                if (passInfos[candidate].culled && m_HasLiveOutgoing[candidate])
                {
                    return i;
                }
            }

#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
            if (mode != ERGSchedulingMode.Default)
            {
                return SelectPerturbedReady(passes, passInfos, mode, seed, step);
            }
#endif

            bool hasOpenGroup = m_OpenGroup.joinedPasses.Count > 0;
            int bestSlot = 0;
            int bestNode = m_Ready[0];
            bool bestCulled = passInfos[bestNode].culled;
            int bestRank = bestCulled ? -1 : ComputeRank(bestNode, passes[bestNode], ref passInfos[bestNode], hasOpenGroup, openGroupScope, asyncComputeSupported, isAttachmentRaster, canJoinOpenGroup);
            int bestEffDecl = m_EffectiveLimitDecl[bestNode];
            bool bestDeclared = m_IsDeclared[bestNode];
            int bestFreed = (!bestCulled && asyncComputeSupported) ? CountFreedTransients(passes[bestNode], resources) : 0;
            int bestDecl = passes[bestNode].declarationIndex;

            for (int i = 1; i < m_Ready.Count; ++i)
            {
                int candidate = m_Ready[i];
                IRGPass pass = passes[candidate];
                bool culled = passInfos[candidate].culled;
                int decl = pass.declarationIndex;

                if (bestCulled && culled)
                {
                    if (decl < bestDecl)
                    {
                        bestSlot = i;
                        bestNode = candidate;
                        bestDecl = decl;
                    }
                    continue;
                }
                if (bestCulled != culled)
                {
                    // Preserve declaration order between unblocking-free culled passes and live passes.
                    if (decl < bestDecl)
                    {
                        bestSlot = i;
                        bestNode = candidate;
                        bestCulled = culled;
                        bestRank = culled ? -1 : ComputeRank(candidate, pass, ref passInfos[candidate], hasOpenGroup, openGroupScope, asyncComputeSupported, isAttachmentRaster, canJoinOpenGroup);
                        bestEffDecl = m_EffectiveLimitDecl[candidate];
                        bestDeclared = m_IsDeclared[candidate];
                        bestFreed = (!culled && asyncComputeSupported) ? CountFreedTransients(pass, resources) : 0;
                        bestDecl = decl;
                    }
                    continue;
                }

                int rank = ComputeRank(candidate, pass, ref passInfos[candidate], hasOpenGroup, openGroupScope, asyncComputeSupported, isAttachmentRaster, canJoinOpenGroup);
                if (rank > bestRank)
                {
                    bestSlot = i;
                    bestNode = candidate;
                    bestRank = rank;
                    bestEffDecl = m_EffectiveLimitDecl[candidate];
                    bestDeclared = m_IsDeclared[candidate];
                    bestFreed = asyncComputeSupported ? CountFreedTransients(pass, resources) : 0;
                    bestDecl = decl;
                    continue;
                }
                if (rank < bestRank)
                {
                    continue;
                }
                int effDecl = m_EffectiveLimitDecl[candidate];
                bool declared = m_IsDeclared[candidate];
                int freed = asyncComputeSupported ? CountFreedTransients(pass, resources) : 0;
                if (IsBetterWithinRank(effDecl, declared, freed, decl, bestEffDecl, bestDeclared, bestFreed, bestDecl))
                {
                    bestSlot = i;
                    bestNode = candidate;
                    bestEffDecl = effDecl;
                    bestDeclared = declared;
                    bestFreed = freed;
                    bestDecl = decl;
                }
            }

            return bestSlot;
        }

        private static bool IsBetterWithinRank(int effDecl, bool declared, int freed, int decl,
            int bestEffDecl, bool bestDeclared, int bestFreed, int bestDecl)
        {
            if (effDecl != bestEffDecl)
            {
                return effDecl < bestEffDecl;
            }
            if (declared != bestDeclared)
            {
                return declared;
            }
            if (freed != bestFreed)
            {
                return freed > bestFreed;
            }
            return decl < bestDecl;
        }

        // Higher rank runs sooner:
        // 4: native render-pass continuation (never split an open group)
        // 3: unanchored declared pass (no sequenced consumer)
        // 2: async compute hoisting (when supported)
        // 1: graphics pass feeding a pending async pass (when supported)
        // 0: ordinary pass or consumer-anchored declared producer (ordered by effective consumer declarationIndex)
        private int ComputeRank(int node, IRGPass pass, ref RGPassCompileInfo info, bool hasOpenGroup,
            int openGroupScope, bool asyncComputeSupported, RGIsAttachmentRaster isAttachmentRaster, RGCanJoinOpenGroup canJoinOpenGroup)
        {
            if (hasOpenGroup && pass.scopeId == openGroupScope && isAttachmentRaster(pass) && canJoinOpenGroup(m_OpenGroup, pass))
            {
                return 4;
            }
            if (m_IsDeclared[node] && m_EffectiveLimitDecl[node] < 0)
            {
                return 3;
            }
            if (asyncComputeSupported)
            {
                if (info.enableAsyncCompute)
                {
                    return 2;
                }
                if (m_FeedsAsync[node])
                {
                    return 1;
                }
            }
            return 0;
        }

#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
        private int SelectPerturbedReady(List<IRGPass> passes, DynamicArray<RGPassCompileInfo> passInfos,
            ERGSchedulingMode mode, uint seed, int step)
        {
            int bestSlot = 0;
            int bestNode = m_Ready[0];
            uint bestHash = mode == ERGSchedulingMode.DeterministicShuffle
                ? MixHash(seed, (uint)passes[bestNode].declarationIndex, (uint)step)
                : 0u;
            int bestDecl = passes[bestNode].declarationIndex;

            for (int i = 1; i < m_Ready.Count; ++i)
            {
                int candidate = m_Ready[i];
                int decl = passes[candidate].declarationIndex;
                bool better;
                if (mode == ERGSchedulingMode.DeclarationOrder)
                {
                    better = decl < bestDecl;
                }
                else if (mode == ERGSchedulingMode.ReverseReady)
                {
                    better = decl > bestDecl;
                }
                else
                {
                    uint hash = MixHash(seed, (uint)decl, (uint)step);
                    better = hash < bestHash || (hash == bestHash && decl < bestDecl);
                    if (better)
                    {
                        bestHash = hash;
                    }
                }
                if (better)
                {
                    bestSlot = i;
                    bestNode = candidate;
                    bestDecl = decl;
                }
            }

            return bestSlot;
        }

        private static uint MixHash(uint seed, uint declarationIndex, uint step)
        {
            uint value = seed ^ (declarationIndex * 0x9E3779B9u) ^ (step * 0x85EBCA6Bu);
            value ^= value >> 16;
            value *= 0x7FEB352Du;
            value ^= value >> 15;
            value *= 0x846CA68Bu;
            value ^= value >> 16;
            return value;
        }
#endif
    }
}
