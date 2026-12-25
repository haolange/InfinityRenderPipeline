using System;
using System.Collections.Generic;

namespace InfinityTech.Rendering.GlobalIllumination
{
    /// <summary>
    /// Which units of per-page work (64-surfel relight chunks, gather bricks) a frame runs within a budget of units. A page
    /// that entered owes one complete pass, done first and continued across frames; it is complete when that pass has
    /// committed (the module publishes or readies the page only then). The others take turns by the frame their last pass
    /// completed, a page whose inputs changed this frame counting DirtyBonus frames older, and resume where their previous
    /// share stopped, so no unit waits longer than the cycle the budget allows. The state stages per frame: Commit keeps it,
    /// a frame that does not commit leaves the committed state, and the next Begin starts from it.
    /// </summary>
    public sealed class PageWorkSchedule
    {
        public const int DirtyBonus = 8;

        private struct PageState
        {
            public int cursor;
            // Units the pass owed since the page entered; 0 once it completed.
            public int remaining;
            public int lastCompleted;
        }

        private PageState[] m_Committed = Array.Empty<PageState>();
        private PageState[] m_Staged = Array.Empty<PageState>();
        private bool[] m_Dirty = Array.Empty<bool>();
        private int[] m_Order = Array.Empty<int>();
        private long[] m_Keys = Array.Empty<long>();

        /// <summary>A new directory: every page starts with nothing owed.</summary>
        public void Resize(int pageCount)
        {
            m_Committed = new PageState[pageCount];
            m_Staged = new PageState[pageCount];
            m_Dirty = new bool[pageCount];
            m_Order = new int[pageCount];
            m_Keys = new long[pageCount];
        }

        /// <summary>A directory whose pages moved: previousOf[page] is the page's old index, -1 for a new page (nothing owed).</summary>
        public void Remap(ReadOnlySpan<int> previousOf)
        {
            PageState[] committed = m_Committed;
            Resize(previousOf.Length);
            for (int page = 0; page < previousOf.Length; ++page)
            {
                if (previousOf[page] >= 0)
                {
                    m_Committed[page] = committed[previousOf[page]];
                }
            }
        }

        public void Begin()
        {
            Array.Copy(m_Committed, m_Staged, m_Committed.Length);
            Array.Clear(m_Dirty, 0, m_Dirty.Length);
        }

        /// <summary>The page entered (or its data was uploaded again): it owes a complete pass over its units.</summary>
        public void Enter(int page, int units)
        {
            m_Staged[page] = new PageState { cursor = 0, remaining = Math.Max(units, 0), lastCompleted = int.MinValue / 2 };
        }

        public void MarkDirty(int page) => m_Dirty[page] = true;

        /// <summary>Whether the page has no pass owed since it entered, as of the last committed frame.</summary>
        public bool IsComplete(int page) => m_Committed[page].remaining == 0;

        /// <summary>The frame the page's last complete pass ended, as of the last committed frame.</summary>
        public int LastCompleted(int page) => m_Committed[page].lastCompleted;

        /// <summary>
        /// Appends (page, unit) pairs for this frame to output, at most budget of them; pages and unitCounts are parallel (the
        /// resident pages taking part and their unit counts).
        /// </summary>
        public void Schedule(ReadOnlySpan<int> pages, ReadOnlySpan<int> unitCounts, int budget, int frame, List<(int page, int unit)> output)
        {
            // Each page takes part once: the scratch holds the directory's page count (Resize).
            int count = pages.Length;
            for (int i = 0; i < count; ++i)
            {
                int page = pages[i];
                PageState state = m_Staged[page];
                m_Order[i] = i;
                // Owed passes first (in page order), then the longest waiting.
                m_Keys[i] = state.remaining > 0 ? long.MinValue + i : (long)state.lastCompleted - (m_Dirty[page] ? DirtyBonus : 0);
            }
            Array.Sort(m_Keys, m_Order, 0, count);
            int left = budget;
            for (int k = 0; k < count && left > 0; ++k)
            {
                int i = m_Order[k];
                int page = pages[i];
                int units = unitCounts[i];
                ref PageState state = ref m_Staged[page];
                if (units <= 0)
                {
                    state.remaining = 0;
                    state.lastCompleted = frame;
                    continue;
                }
                int take = Math.Min(state.remaining > 0 ? state.remaining : units, left);
                for (int u = 0; u < take; ++u)
                {
                    output.Add((page, (state.cursor + u) % units));
                }
                bool wrapped = state.cursor + take >= units;
                state.cursor = (state.cursor + take) % units;
                left -= take;
                if (state.remaining > 0)
                {
                    state.remaining -= take;
                    if (state.remaining == 0)
                    {
                        state.lastCompleted = frame;
                    }
                }
                else if (wrapped)
                {
                    state.lastCompleted = frame;
                }
            }
        }

        public void Commit() => (m_Committed, m_Staged) = (m_Staged, m_Committed);
    }
}
