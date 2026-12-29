using System;
using System.Collections.Generic;

namespace InfinityTech.Rendering.GlobalIllumination
{
    /// <summary>
    /// First-fit allocation of contiguous ranges in [0, capacity): free ranges sorted by start and coalesced on release.
    /// A failed allocation returns false; the caller owns the policy (skip the page, count it).
    /// </summary>
    public sealed class RangeAllocator
    {
        private readonly List<(int start, int length)> m_Free = new List<(int, int)>();

        public int capacity { get; }
        public int freeCount { get; private set; }

        public RangeAllocator(int capacity)
        {
            if (capacity < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(capacity));
            }
            this.capacity = capacity;
            Reset();
        }

        public void Reset()
        {
            m_Free.Clear();
            if (capacity > 0)
            {
                m_Free.Add((0, capacity));
            }
            freeCount = capacity;
        }

        public bool TryAllocate(int length, out int start)
        {
            if (length <= 0)
            {
                start = 0;
                return length == 0;
            }
            for (int i = 0; i < m_Free.Count; ++i)
            {
                (int freeStart, int freeLength) = m_Free[i];
                if (freeLength < length)
                {
                    continue;
                }
                start = freeStart;
                if (freeLength == length)
                {
                    m_Free.RemoveAt(i);
                }
                else
                {
                    m_Free[i] = (freeStart + length, freeLength - length);
                }
                freeCount -= length;
                return true;
            }
            start = -1;
            return false;
        }

        public void Release(int start, int length)
        {
            if (length <= 0)
            {
                return;
            }
            if (start < 0 || start + length > capacity)
            {
                throw new ArgumentOutOfRangeException(nameof(start), $"Range [{start}, {start + length}) is outside [0, {capacity}).");
            }
            int index = 0;
            while (index < m_Free.Count && m_Free[index].start < start)
            {
                ++index;
            }
            bool overlapsPrevious = index > 0 && m_Free[index - 1].start + m_Free[index - 1].length > start;
            bool overlapsNext = index < m_Free.Count && start + length > m_Free[index].start;
            if (overlapsPrevious || overlapsNext)
            {
                throw new InvalidOperationException($"Range [{start}, {start + length}) is released twice.");
            }
            m_Free.Insert(index, (start, length));
            freeCount += length;
            if (index + 1 < m_Free.Count && m_Free[index].start + m_Free[index].length == m_Free[index + 1].start)
            {
                m_Free[index] = (m_Free[index].start, m_Free[index].length + m_Free[index + 1].length);
                m_Free.RemoveAt(index + 1);
            }
            if (index > 0 && m_Free[index - 1].start + m_Free[index - 1].length == m_Free[index].start)
            {
                m_Free[index - 1] = (m_Free[index - 1].start, m_Free[index - 1].length + m_Free[index].length);
                m_Free.RemoveAt(index);
            }
        }
    }
}
