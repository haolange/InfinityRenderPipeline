using System;
using System.Collections.Generic;

namespace InfinityTech.Rendering.GlobalIllumination
{
    public enum EBrickTransport : byte
    {
        // The brick's gather sources, probe statics and depth moments hold the current geometry.
        Valid = 0,
        // Geometry within the transport distance changed since they were written: they lag until a trace.
        Stale = 1,
        // Nothing wrote them yet (a synthesized page's brick): the page does not publish before every brick is traced.
        Unproduced = 2,
    }

    /// <summary>
    /// Which bricks of the shading pages the runtime transport producer traces. A cooked page enters with every brick Valid,
    /// a synthesized page with every brick Unproduced; a changed transport geometry box marks the bricks within the transport
    /// distance Stale. Each frame takes at most a budget of bricks: Unproduced bricks first, pages in the caller's priority
    /// order, then Stale ones, the page whose Stale bricks wait longest first (the caller's order among pages that wait since
    /// the same frame) and each page from where its last share stopped. Geometry that moves every frame marks the same bricks
    /// again every frame, so no brick waits longer than the cycle the budget allows. Marks stay whatever the frame does (they
    /// record a change that happened); what a frame traced stages and becomes Valid only when it commits, and a page is
    /// produced from the frame its last Unproduced brick commits.
    /// </summary>
    public sealed class BrickTransportTable
    {
        // Per directory page: the committed states (null: no bricks), a working array of the same length that holds the staged
        // states of a page this frame touched (kept for reuse), and whether the staged page has no bricks.
        private EBrickTransport[][] m_Committed = Array.Empty<EBrickTransport[]>();
        private EBrickTransport[][] m_Working = Array.Empty<EBrickTransport[]>();
        private bool[] m_Touched = Array.Empty<bool>(), m_StagedAbsent = Array.Empty<bool>();
        private int[] m_ProducedFrames = Array.Empty<int>(), m_StagedProducedFrames = Array.Empty<int>();
        private readonly List<int> m_TouchedPages = new List<int>(64);

        // A page's turn at its Stale bricks.
        private struct StaleTurn
        {
            // The transaction since which the page has Stale bricks that wait; 0 when it has none.
            public int since;
            // The brick the turn continues from, and how many bricks it visited: it ends after one visit of each.
            public int cursor, visited;
        }

        private StaleTurn[] m_Turns = Array.Empty<StaleTurn>(), m_StagedTurns = Array.Empty<StaleTurn>();
        // Advances with every transaction, from 1.
        private int m_Transaction = 1;
        // Schedule's page order: the turn's start, then the caller's position.
        private long[] m_StaleKeys = Array.Empty<long>();
        private int[] m_StalePages = Array.Empty<int>();

        /// <summary>A new directory: no page has bricks.</summary>
        public void Resize(int pageCount)
        {
            m_Committed = new EBrickTransport[pageCount][];
            m_Working = new EBrickTransport[pageCount][];
            m_Touched = new bool[pageCount];
            m_StagedAbsent = new bool[pageCount];
            m_ProducedFrames = new int[pageCount];
            m_StagedProducedFrames = new int[pageCount];
            m_Turns = new StaleTurn[pageCount];
            m_StagedTurns = new StaleTurn[pageCount];
            m_StaleKeys = new long[pageCount];
            m_StalePages = new int[pageCount];
            m_TouchedPages.Clear();
        }

        /// <summary>
        /// A directory whose pages moved: previousOf[page] is the page's index in the old directory, -1 for a new page. Only
        /// between transactions.
        /// </summary>
        public void Remap(ReadOnlySpan<int> previousOf)
        {
            EBrickTransport[][] committed = m_Committed, working = m_Working;
            int[] produced = m_ProducedFrames;
            StaleTurn[] turns = m_Turns;
            Resize(previousOf.Length);
            for (int page = 0; page < previousOf.Length; ++page)
            {
                int previous = previousOf[page];
                if (previous >= 0)
                {
                    m_Committed[page] = committed[previous];
                    m_Working[page] = working[previous];
                    m_ProducedFrames[page] = produced[previous];
                    m_Turns[page] = turns[previous];
                }
            }
        }

        public void Begin()
        {
            Rollback();
            Array.Copy(m_ProducedFrames, m_StagedProducedFrames, m_ProducedFrames.Length);
            Array.Copy(m_Turns, m_StagedTurns, m_Turns.Length);
            ++m_Transaction;
        }

        /// <summary>The page started shading this frame: its bricks are Valid (cooked) or Unproduced (synthesized).</summary>
        public void Enter(int page, int brickCount, bool produced, int frame)
        {
            EBrickTransport[] states = Working(page, brickCount);
            Array.Fill(states, produced ? EBrickTransport.Valid : EBrickTransport.Unproduced);
            Touch(page);
            m_StagedAbsent[page] = false;
            m_StagedProducedFrames[page] = produced ? frame : int.MaxValue;
            m_StagedTurns[page] = default;
        }

        /// <summary>The page stopped shading: it has no bricks.</summary>
        public void Leave(int page)
        {
            Touch(page);
            m_StagedAbsent[page] = true;
            m_StagedProducedFrames[page] = int.MaxValue;
            m_StagedTurns[page] = default;
        }

        /// <summary>A transport geometry change reached the brick: Valid becomes Stale, in the committed and the staged state.</summary>
        public void MarkStale(int page, int brick)
        {
            MarkStale(m_Committed[page], brick, ref m_Turns[page]);
            // An untouched page's staged states are its committed ones; its staged turn is its own copy.
            MarkStale(!m_Touched[page] ? m_Committed[page] : m_StagedAbsent[page] ? null : m_Working[page], brick, ref m_StagedTurns[page]);
        }

        private void MarkStale(EBrickTransport[] states, int brick, ref StaleTurn turn)
        {
            if (states == null || states[brick] == EBrickTransport.Unproduced)
            {
                return;
            }
            states[brick] = EBrickTransport.Stale;
            turn.since = turn.since == 0 ? m_Transaction : turn.since;
        }

        /// <summary>Whether the page has bricks, every one of them traced at least once, as of the last committed frame.</summary>
        public bool IsProduced(int page) => m_Committed[page] != null && m_ProducedFrames[page] != int.MaxValue;

        /// <summary>
        /// Whether the page has bricks, every one traced at least once, in this frame's staged state (an entered or reseeded
        /// page is not, whatever was committed).
        /// </summary>
        public bool IsStagedProduced(int page) => m_Touched[page]
            ? !m_StagedAbsent[page] && m_StagedProducedFrames[page] != int.MaxValue
            : IsProduced(page);

        /// <summary>The frame the page's last Unproduced brick was traced (committed).</summary>
        public int ProducedFrame(int page) => m_ProducedFrames[page];

        public EBrickTransport State(int page, int brick) => m_Committed[page][brick];

        /// <summary>
        /// Appends (page, brick) pairs to trace this frame, at most budget: every page's Unproduced bricks in the given order,
        /// then the Stale bricks by turns. The pages are the shading pages (entered ones included) in priority order.
        /// </summary>
        public void Schedule(ReadOnlySpan<int> pages, int budget, int frame, List<(int page, int brick)> output)
        {
            int left = budget;
            for (int k = 0; k < pages.Length && left > 0; ++k)
            {
                int page = pages[k];
                if (m_StagedProducedFrames[page] != int.MaxValue)
                {
                    continue;
                }
                EBrickTransport[] states = StagedStates(page);
                if (states == null)
                {
                    continue;
                }
                for (int brick = 0; brick < states.Length && left > 0; ++brick)
                {
                    if (states[brick] == EBrickTransport.Unproduced)
                    {
                        states[brick] = EBrickTransport.Valid;
                        output.Add((page, brick));
                        --left;
                    }
                }
                if (Array.IndexOf(states, EBrickTransport.Unproduced) < 0)
                {
                    m_StagedProducedFrames[page] = frame;
                }
            }

            int waiting = 0;
            for (int k = 0; k < pages.Length && left > 0; ++k)
            {
                if (m_StagedTurns[pages[k]].since != 0)
                {
                    m_StaleKeys[waiting] = (long)m_StagedTurns[pages[k]].since << 32 | (uint)k;
                    m_StalePages[waiting++] = pages[k];
                }
            }
            Array.Sort(m_StaleKeys, m_StalePages, 0, waiting);
            for (int k = 0; k < waiting && left > 0; ++k)
            {
                int page = m_StalePages[k];
                EBrickTransport[] states = StagedStates(page);
                ref StaleTurn turn = ref m_StagedTurns[page];
                for (; turn.visited < states.Length && left > 0; ++turn.visited)
                {
                    int brick = turn.cursor;
                    turn.cursor = (brick + 1) % states.Length;
                    if (states[brick] == EBrickTransport.Stale)
                    {
                        states[brick] = EBrickTransport.Valid;
                        output.Add((page, brick));
                        --left;
                    }
                }
                if (turn.visited == states.Length)
                {
                    // The turn is over; bricks marked again since it visited them wait for the next one, from now.
                    turn.visited = 0;
                    turn.since = Array.IndexOf(states, EBrickTransport.Stale) >= 0 ? m_Transaction : 0;
                }
            }
        }

        // The staged states of a page: the committed ones copied into its working array on the frame's first write.
        private EBrickTransport[] StagedStates(int page)
        {
            if (m_Touched[page])
            {
                return m_StagedAbsent[page] ? null : m_Working[page];
            }
            EBrickTransport[] committed = m_Committed[page];
            if (committed == null)
            {
                return null;
            }
            EBrickTransport[] states = Working(page, committed.Length);
            Array.Copy(committed, states, committed.Length);
            Touch(page);
            m_StagedAbsent[page] = false;
            return states;
        }

        // The page's working array at the length its bricks need, allocated when the page first needs one of that length.
        private EBrickTransport[] Working(int page, int length)
        {
            if (m_Working[page] == null || m_Working[page].Length != length)
            {
                m_Working[page] = new EBrickTransport[length];
            }
            return m_Working[page];
        }

        private void Touch(int page)
        {
            if (!m_Touched[page])
            {
                m_Touched[page] = true;
                m_TouchedPages.Add(page);
            }
        }

        public void Commit()
        {
            foreach (int page in m_TouchedPages)
            {
                EBrickTransport[] previous = m_Committed[page];
                m_Committed[page] = m_StagedAbsent[page] ? null : m_Working[page];
                // The old committed array becomes the working array for reuse (a page that left keeps its working array).
                if (!m_StagedAbsent[page])
                {
                    m_Working[page] = previous;
                }
            }
            (m_ProducedFrames, m_StagedProducedFrames) = (m_StagedProducedFrames, m_ProducedFrames);
            (m_Turns, m_StagedTurns) = (m_StagedTurns, m_Turns);
            Rollback();
        }

        /// <summary>Drops the staged frame: what it traced stays as it was.</summary>
        public void Rollback()
        {
            foreach (int page in m_TouchedPages)
            {
                m_Touched[page] = false;
                m_StagedAbsent[page] = false;
            }
            m_TouchedPages.Clear();
        }
    }
}
