using System;
using System.Collections.Generic;
using System.Numerics;

namespace InfinityTech.Rendering.GlobalIllumination
{
    public enum EPageResidency : byte
    {
        None = 0,
        // The page's surfels are resident and relight; its probes are not in the pool.
        Transport = 1,
        // Transport, and the page's bricks are in the pool: surfaces sample it.
        Shading = 2,
    }

    /// <summary>One page of the residency directory: its coordinate, sizes and the directory pages its gather sources read.</summary>
    public struct ResidencyPage
    {
        public PageCoord coord;
        // The surfels that relight, cooked and runtime, and the clusters of the cooked ones: one range of the surfel pool.
        public int surfelCount;
        public int clusterCount;
        public int brickCount;
        public int seamCount;
        // Into the directory's dependency list: directory page indices, or -1 for a page outside the directory.
        public int dependencyFirst;
        public int dependencyCount;

        public int poolSurfelCount => surfelCount + clusterCount;
    }

    /// <summary>Where a resident page's data sits: page slot (with its generation), surfel range, brick slots and seams.</summary>
    public struct PageAllocation
    {
        public int slot;
        public uint generation;
        public int surfelBase;
        public int brickBase;
        public int seamBase;
    }

    /// <summary>
    /// Which directory pages are resident, chosen around the frame's interest points. A page shades only when it and every
    /// page its sources read have been transport resident and ready (relit from captured surfels) since an earlier frame, so a
    /// gather never reads a surfel that has not been lit; the transport capacity is reserved for those pages first and the
    /// rest fills with the nearest pages. Resident pages keep a hysteresis bonus of half a page.
    ///
    /// <see cref="Stage"/> computes and allocates the next residency; <see cref="Commit"/> publishes it and moves the left
    /// pages' allocations into the open retire batch; <see cref="Rollback"/> frees what was staged. A retire batch closes
    /// with <see cref="CloseRetireBatch"/> and returns its ranges with <see cref="ReleaseRetireBatch"/> once the reuse fence
    /// of its frame has passed (the caller owns the fence).
    /// </summary>
    public sealed class PageResidency
    {
        private enum EAllocation : byte { Slot, Surfels, Bricks, Seams }

        private readonly int m_ShadingCapacity, m_TransportCapacity;
        private readonly RangeAllocator m_Surfels, m_Bricks, m_Seams;
        private readonly Stack<int> m_FreeSlots = new Stack<int>();
        private readonly uint[] m_SlotGenerations;

        private ResidencyPage[] m_Pages = Array.Empty<ResidencyPage>();
        private int[] m_Dependencies = Array.Empty<int>();
        private int m_PageCount;

        private EPageResidency[] m_Committed = Array.Empty<EPageResidency>();
        private EPageResidency[] m_Staged = Array.Empty<EPageResidency>();
        private PageAllocation[] m_CommittedAllocations = Array.Empty<PageAllocation>();
        private PageAllocation[] m_StagedAllocations = Array.Empty<PageAllocation>();
        private bool[] m_Ready = Array.Empty<bool>();
        private float[] m_Scores = Array.Empty<float>();
        private int[] m_Order = Array.Empty<int>();

        private readonly List<(EAllocation kind, int start, int length)> m_StagedNew = new List<(EAllocation, int, int)>();
        private readonly List<(EAllocation kind, int start, int length)> m_StagedRetired = new List<(EAllocation, int, int)>();
        private readonly List<(EAllocation kind, int start, int length)> m_DirectoryRetired = new List<(EAllocation, int, int)>();
        private readonly RetireQueue<(EAllocation kind, int start, int length)> m_Retired = new RetireQueue<(EAllocation, int, int)>();
        private readonly List<int> m_Entered = new List<int>();
        private bool m_Staging;

        /// <summary>Shading candidates held back this stage because a page they read is not yet ready.</summary>
        public int pagesWaitingDependencies { get; private set; }
        /// <summary>Pages that could never shade because a page they read is not in the directory.</summary>
        public int pagesMissingDependencies { get; private set; }
        /// <summary>Pages the capacities admitted but whose ranges did not fit (fragmentation).</summary>
        public int allocationFailures { get; private set; }
        /// <summary>Shading candidates held back this stage because a capacity is full (transport slots, surfels, bricks, seams).</summary>
        public int pagesOverBudget { get; private set; }

        public int pageCount => m_PageCount;

        public PageResidency(in GlobalIlluminationCapacity capacity)
            : this(capacity.shadingPages, capacity.transportPages, capacity.surfels, capacity.atlasBrickCount, capacity.seams)
        {
        }

        public PageResidency(int shadingCapacity, int transportCapacity, int surfelCapacity, int brickCapacity, int seamCapacity)
        {
            m_ShadingCapacity = shadingCapacity;
            m_TransportCapacity = transportCapacity;
            m_Surfels = new RangeAllocator(surfelCapacity);
            m_Bricks = new RangeAllocator(brickCapacity);
            m_Seams = new RangeAllocator(seamCapacity);
            m_SlotGenerations = new uint[transportCapacity];
            for (int slot = transportCapacity - 1; slot >= 0; --slot)
            {
                m_FreeSlots.Push(slot);
            }
        }

        public EPageResidency Level(int page) => m_Committed[page];

        public PageAllocation Allocation(int page) => m_CommittedAllocations[page];

        public bool IsReady(int page) => m_Ready[page];

        /// <summary>Pages that entered transport residency in the staged selection (read between Stage and Commit).</summary>
        public IReadOnlyList<int> enteredPages => m_Entered;

        public EPageResidency StagedLevel(int page) => m_Staged[page];

        public PageAllocation StagedAllocation(int page) => m_StagedAllocations[page];

        /// <summary>
        /// Replaces the directory. Every resident page leaves: its allocations go to the open retire batch, since the GPU may
        /// still read them. Only between transactions.
        /// </summary>
        public void SetDirectory(ResidencyPage[] pages, int pageCount, int[] dependencies)
        {
            if (m_Staging)
            {
                throw new InvalidOperationException("The residency directory changes only between transactions.");
            }
            for (int page = 0; page < m_PageCount; ++page)
            {
                if (m_Committed[page] != EPageResidency.None)
                {
                    RetireInto(m_DirectoryRetired, m_Committed[page], m_CommittedAllocations[page], page, EPageResidency.None);
                }
            }
            m_Retired.AddRange(m_DirectoryRetired);
            m_DirectoryRetired.Clear();
            m_Pages = pages;
            m_PageCount = pageCount;
            m_Dependencies = dependencies;
            m_Committed = new EPageResidency[pageCount];
            m_Staged = new EPageResidency[pageCount];
            m_CommittedAllocations = new PageAllocation[pageCount];
            m_StagedAllocations = new PageAllocation[pageCount];
            m_Ready = new bool[pageCount];
            m_Scores = new float[pageCount];
            m_Order = new int[pageCount];
            pagesMissingDependencies = 0;
            for (int page = 0; page < pageCount; ++page)
            {
                pagesMissingDependencies += HasMissingDependency(page) ? 1 : 0;
            }
        }

        /// <summary>
        /// Replaces the directory, keeping what the old one's pages hold: previousOf[page] is the page's index in the old
        /// directory (-1 for a new page), and a kept page keeps its level, allocation and readiness (it must have the same
        /// surfel, brick and seam counts). An old resident page that is not kept leaves: its allocations go to the open retire
        /// batch. Only between transactions.
        /// </summary>
        public void ReplaceDirectory(ResidencyPage[] pages, int pageCount, int[] dependencies, ReadOnlySpan<int> previousOf)
        {
            if (m_Staging)
            {
                throw new InvalidOperationException("The residency directory changes only between transactions.");
            }
            var kept = new bool[m_PageCount];
            var committed = new EPageResidency[pageCount];
            var allocations = new PageAllocation[pageCount];
            var ready = new bool[pageCount];
            for (int page = 0; page < pageCount; ++page)
            {
                int previous = previousOf[page];
                if (previous < 0)
                {
                    continue;
                }
                ResidencyPage before = m_Pages[previous], after = pages[page];
                if (before.surfelCount != after.surfelCount || before.clusterCount != after.clusterCount || before.brickCount != after.brickCount || before.seamCount != after.seamCount)
                {
                    throw new InvalidOperationException($"Directory page {page} keeps page {previous} with other counts.");
                }
                kept[previous] = true;
                committed[page] = m_Committed[previous];
                allocations[page] = m_CommittedAllocations[previous];
                ready[page] = m_Ready[previous];
            }
            for (int page = 0; page < m_PageCount; ++page)
            {
                if (!kept[page] && m_Committed[page] != EPageResidency.None)
                {
                    RetireInto(m_DirectoryRetired, m_Committed[page], m_CommittedAllocations[page], page, EPageResidency.None);
                }
            }
            m_Retired.AddRange(m_DirectoryRetired);
            m_DirectoryRetired.Clear();
            m_Pages = pages;
            m_PageCount = pageCount;
            m_Dependencies = dependencies;
            m_Committed = committed;
            m_CommittedAllocations = allocations;
            m_Ready = ready;
            m_Staged = new EPageResidency[pageCount];
            m_StagedAllocations = new PageAllocation[pageCount];
            m_Scores = new float[pageCount];
            m_Order = new int[pageCount];
            pagesMissingDependencies = 0;
            for (int page = 0; page < pageCount; ++page)
            {
                pagesMissingDependencies += HasMissingDependency(page) ? 1 : 0;
            }
        }

        /// <summary>Marks a transport-resident page relit from its captured surfels: it may now feed a shading page.</summary>
        public void MarkReady(int page)
        {
            if (m_Committed[page] == EPageResidency.None)
            {
                throw new InvalidOperationException($"Directory page {page} is not resident.");
            }
            m_Ready[page] = true;
        }

        /// <summary>
        /// The resident surfels' incoming light was reset (an upload from cooked data): no page is ready until it is relit again,
        /// so no shading page gathers from unrelit surfels.
        /// </summary>
        public void ClearReady() => Array.Clear(m_Ready, 0, m_PageCount);

        /// <summary>Stages the residency around the interest points. With none, the committed residency stays.</summary>
        public void Stage(ReadOnlySpan<Vector3> interestPoints)
        {
            if (m_Staging)
            {
                throw new InvalidOperationException("A residency transaction is already open.");
            }
            m_Staging = true;
            m_StagedNew.Clear();
            m_StagedRetired.Clear();
            m_Entered.Clear();
            Array.Copy(m_Committed, m_Staged, m_PageCount);
            Array.Copy(m_CommittedAllocations, m_StagedAllocations, m_PageCount);
            pagesWaitingDependencies = 0;
            allocationFailures = 0;
            pagesOverBudget = 0;
            if (interestPoints.Length == 0 || m_PageCount == 0)
            {
                return;
            }

            for (int page = 0; page < m_PageCount; ++page)
            {
                m_Scores[page] = Score(page, interestPoints);
                m_Order[page] = page;
            }
            Array.Sort(m_Scores, m_Order, 0, m_PageCount);

            Array.Clear(m_Staged, 0, m_PageCount);
            int shadingCount = 0, transportCount = 0, brickSum = 0, seamSum = 0, surfelSum = 0;
            for (int rank = 0; rank < m_PageCount && shadingCount < m_ShadingCapacity; ++rank)
            {
                int page = m_Order[rank];
                if (HasMissingDependency(page))
                {
                    continue;
                }
                if (!ReserveTransport(page, ref transportCount, ref surfelSum))
                {
                    ++pagesOverBudget;
                    continue;
                }
                if (!DependenciesReady(page))
                {
                    ++pagesWaitingDependencies;
                    continue;
                }
                if (brickSum + m_Pages[page].brickCount > m_Bricks.capacity || seamSum + m_Pages[page].seamCount > m_Seams.capacity)
                {
                    ++pagesOverBudget;
                    continue;
                }
                m_Staged[page] = EPageResidency.Shading;
                brickSum += m_Pages[page].brickCount;
                seamSum += m_Pages[page].seamCount;
                ++shadingCount;
            }
            for (int rank = 0; rank < m_PageCount && transportCount < m_TransportCapacity; ++rank)
            {
                int page = m_Order[rank];
                if (m_Staged[page] == EPageResidency.None && surfelSum + m_Pages[page].poolSurfelCount <= m_Surfels.capacity)
                {
                    m_Staged[page] = EPageResidency.Transport;
                    surfelSum += m_Pages[page].poolSurfelCount;
                    ++transportCount;
                }
            }

            // Leaving first, so a shading page dropping to transport frees its bricks before others allocate. Freed ranges
            // wait for the fence; only the open batch returns them.
            for (int page = 0; page < m_PageCount; ++page)
            {
                if (m_Staged[page] < m_Committed[page])
                {
                    RetireInto(m_StagedRetired, m_Committed[page], m_CommittedAllocations[page], page, m_Staged[page]);
                }
            }
            for (int page = 0; page < m_PageCount; ++page)
            {
                EPageResidency target = m_Staged[page];
                EPageResidency committed = m_Committed[page];
                if (target != EPageResidency.None && committed == EPageResidency.None && !AllocateTransport(page))
                {
                    m_Staged[page] = EPageResidency.None;
                    ++allocationFailures;
                    continue;
                }
                if (target == EPageResidency.Shading && committed != EPageResidency.Shading && !AllocateShading(page))
                {
                    m_Staged[page] = EPageResidency.Transport;
                    ++allocationFailures;
                }
            }
        }

        public void Commit()
        {
            if (!m_Staging)
            {
                throw new InvalidOperationException("Commit needs a staged residency.");
            }
            m_Staging = false;
            for (int page = 0; page < m_PageCount; ++page)
            {
                if (m_Staged[page] == EPageResidency.None)
                {
                    m_Ready[page] = false;
                }
            }
            (m_Committed, m_Staged) = (m_Staged, m_Committed);
            (m_CommittedAllocations, m_StagedAllocations) = (m_StagedAllocations, m_CommittedAllocations);
            m_Retired.AddRange(m_StagedRetired);
            m_StagedRetired.Clear();
            m_StagedNew.Clear();
        }

        public void Rollback()
        {
            if (!m_Staging)
            {
                return;
            }
            m_Staging = false;
            foreach ((EAllocation kind, int start, int length) in m_StagedNew)
            {
                Release(kind, start, length);
            }
            m_StagedNew.Clear();
            m_StagedRetired.Clear();
            m_Entered.Clear();
        }

        /// <summary>Closes the open retire batch; its ranges return with <see cref="ReleaseRetireBatch"/>.</summary>
        public int CloseRetireBatch() => m_Retired.Close();

        public void ReleaseRetireBatch(int ticket)
        {
            List<(EAllocation kind, int start, int length)> batch = m_Retired.Take(ticket);
            foreach ((EAllocation kind, int start, int length) in batch)
            {
                Release(kind, start, length);
            }
            m_Retired.Recycle(batch);
        }

        // Distance from the nearest interest point to the page box; resident pages get half a page of hysteresis.
        private float Score(int page, ReadOnlySpan<Vector3> interestPoints)
        {
            Vector3 min = PageAddress.OriginOf(m_Pages[page].coord);
            Vector3 max = min + new Vector3(PageAddress.PageSize);
            float best = float.MaxValue;
            foreach (Vector3 point in interestPoints)
            {
                Vector3 outside = Vector3.Max(Vector3.Max(min - point, point - max), Vector3.Zero);
                best = MathF.Min(best, outside.Length());
            }
            return m_Committed[page] != EPageResidency.None ? best - 0.5f * PageAddress.PageSize : best;
        }

        private bool HasMissingDependency(int page)
        {
            for (int i = 0; i < m_Pages[page].dependencyCount; ++i)
            {
                if (m_Dependencies[m_Pages[page].dependencyFirst + i] < 0)
                {
                    return true;
                }
            }
            return false;
        }

        private bool DependenciesReady(int page)
        {
            if (m_Committed[page] == EPageResidency.None || !m_Ready[page])
            {
                return false;
            }
            for (int i = 0; i < m_Pages[page].dependencyCount; ++i)
            {
                int dependency = m_Dependencies[m_Pages[page].dependencyFirst + i];
                if (m_Committed[dependency] == EPageResidency.None || !m_Ready[dependency])
                {
                    return false;
                }
            }
            return true;
        }

        // Reserves transport for the page and every page it reads, or nothing when they do not all fit.
        private bool ReserveTransport(int page, ref int transportCount, ref int surfelSum)
        {
            int count = transportCount, surfels = surfelSum;
            bool Fits(int candidate, ref int countRef, ref int surfelRef)
            {
                if (m_Staged[candidate] != EPageResidency.None)
                {
                    return true;
                }
                countRef += 1;
                surfelRef += m_Pages[candidate].poolSurfelCount;
                return countRef <= m_TransportCapacity && surfelRef <= m_Surfels.capacity;
            }
            // Duplicates in a dependency list would count twice; the baker writes each page once.
            if (!Fits(page, ref count, ref surfels))
            {
                return false;
            }
            for (int i = 0; i < m_Pages[page].dependencyCount; ++i)
            {
                if (!Fits(m_Dependencies[m_Pages[page].dependencyFirst + i], ref count, ref surfels))
                {
                    return false;
                }
            }
            MarkTransport(page);
            for (int i = 0; i < m_Pages[page].dependencyCount; ++i)
            {
                MarkTransport(m_Dependencies[m_Pages[page].dependencyFirst + i]);
            }
            transportCount = count;
            surfelSum = surfels;
            return true;
        }

        private void MarkTransport(int page)
        {
            if (m_Staged[page] == EPageResidency.None)
            {
                m_Staged[page] = EPageResidency.Transport;
            }
        }

        private bool AllocateTransport(int page)
        {
            if (m_FreeSlots.Count == 0 || !m_Surfels.TryAllocate(m_Pages[page].poolSurfelCount, out int surfelBase))
            {
                return false;
            }
            int slot = m_FreeSlots.Pop();
            ++m_SlotGenerations[slot];
            m_StagedNew.Add((EAllocation.Slot, slot, 1));
            m_StagedNew.Add((EAllocation.Surfels, surfelBase, m_Pages[page].poolSurfelCount));
            m_StagedAllocations[page] = new PageAllocation { slot = slot, generation = m_SlotGenerations[slot], surfelBase = surfelBase, brickBase = -1, seamBase = -1 };
            m_Entered.Add(page);
            return true;
        }

        private bool AllocateShading(int page)
        {
            if (!m_Bricks.TryAllocate(m_Pages[page].brickCount, out int brickBase))
            {
                return false;
            }
            if (!m_Seams.TryAllocate(m_Pages[page].seamCount, out int seamBase))
            {
                m_Bricks.Release(brickBase, m_Pages[page].brickCount);
                return false;
            }
            m_StagedNew.Add((EAllocation.Bricks, brickBase, m_Pages[page].brickCount));
            m_StagedNew.Add((EAllocation.Seams, seamBase, m_Pages[page].seamCount));
            m_StagedAllocations[page].brickBase = brickBase;
            m_StagedAllocations[page].seamBase = seamBase;
            return true;
        }

        private void RetireInto(List<(EAllocation, int, int)> batch, EPageResidency from, in PageAllocation allocation, int page, EPageResidency to)
        {
            if (from == EPageResidency.Shading)
            {
                batch.Add((EAllocation.Bricks, allocation.brickBase, m_Pages[page].brickCount));
                batch.Add((EAllocation.Seams, allocation.seamBase, m_Pages[page].seamCount));
                m_StagedAllocations[page].brickBase = -1;
                m_StagedAllocations[page].seamBase = -1;
            }
            if (to == EPageResidency.None)
            {
                batch.Add((EAllocation.Slot, allocation.slot, 1));
                batch.Add((EAllocation.Surfels, allocation.surfelBase, m_Pages[page].poolSurfelCount));
            }
        }

        private void Release(EAllocation kind, int start, int length)
        {
            switch (kind)
            {
                case EAllocation.Slot: m_FreeSlots.Push(start); break;
                case EAllocation.Surfels: m_Surfels.Release(start, length); break;
                case EAllocation.Bricks: m_Bricks.Release(start, length); break;
                case EAllocation.Seams: m_Seams.Release(start, length); break;
            }
        }
    }
}
