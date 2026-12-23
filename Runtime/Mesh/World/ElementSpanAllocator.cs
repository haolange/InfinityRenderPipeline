using System;
using Unity.Collections;
using Unity.Mathematics;

namespace InfinityTech.Rendering.MeshPipeline
{
    /// <summary>
    /// Contiguous span allocator over shared set-element slots with sorted free-span coalescing and tail trimming.
    /// </summary>
    internal struct ElementSpanAllocator : IDisposable
    {
        private NativeList<int2> m_FreeSpans;
        private int m_HighWater;

        public int HighWater => m_HighWater;

        public void Init(int capacity = 64)
        {
            m_FreeSpans = new NativeList<int2>(capacity, Allocator.Persistent);
            m_HighWater = 0;
        }

        public int Allocate(int length)
        {
            if (length <= 0)
            {
                return 0;
            }
            for (int i = 0; i < m_FreeSpans.Length; ++i)
            {
                int2 span = m_FreeSpans[i];
                if (span.y < length)
                {
                    continue;
                }
                int allocated = span.x;
                if (span.y == length)
                {
                    m_FreeSpans.RemoveAt(i);
                }
                else
                {
                    m_FreeSpans[i] = new int2(span.x + length, span.y - length);
                }
                return allocated;
            }
            int tail = m_HighWater;
            m_HighWater += length;
            return tail;
        }

        public void Free(int offset, int length)
        {
            if (length <= 0)
            {
                return;
            }
            int insertAt = 0;
            while (insertAt < m_FreeSpans.Length && m_FreeSpans[insertAt].x < offset)
            {
                insertAt++;
            }

            if (insertAt > 0)
            {
                int2 prev = m_FreeSpans[insertAt - 1];
                if (prev.x + prev.y == offset)
                {
                    offset = prev.x;
                    length += prev.y;
                    m_FreeSpans.RemoveAt(insertAt - 1);
                    insertAt--;
                }
            }

            if (insertAt < m_FreeSpans.Length)
            {
                int2 next = m_FreeSpans[insertAt];
                if (offset + length == next.x)
                {
                    length += next.y;
                    m_FreeSpans.RemoveAt(insertAt);
                }
            }

            if (offset + length == m_HighWater)
            {
                m_HighWater = offset;
                return;
            }

            m_FreeSpans.Add(default);
            for (int i = m_FreeSpans.Length - 1; i > insertAt; --i)
            {
                m_FreeSpans[i] = m_FreeSpans[i - 1];
            }
            m_FreeSpans[insertAt] = new int2(offset, length);
        }

        public void Dispose()
        {
            if (m_FreeSpans.IsCreated)
            {
                m_FreeSpans.Dispose();
            }
            m_HighWater = 0;
        }
    }
}
