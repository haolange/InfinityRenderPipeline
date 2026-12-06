using System;
using System.Collections.Generic;

namespace InfinityTech.Rendering.GPUResource
{
    /// <summary>
    /// The copies an atlas queued this frame and the ones a camera's recording took: that camera's queue observer reads
    /// them after recording (TakeRecorded), and the next camera's Take reuses the array, which grows by doubling.
    /// </summary>
    internal sealed class AtlasUploadQueue<T> where T : struct
    {
        readonly List<T> m_Pending = new List<T>();
        T[] m_Recorded;
        int m_RecordedCount;

        public List<T> Pending => m_Pending;

        public bool Take(out T[] uploads, out int count)
        {
            count = m_Pending.Count;
            if (count == 0)
            {
                uploads = null;
                return false;
            }
            if (m_Recorded == null || m_Recorded.Length < count)
            {
                int capacity = m_Recorded == null ? 4 : m_Recorded.Length;
                while (capacity < count)
                {
                    capacity *= 2;
                }
                m_Recorded = new T[capacity];
            }
            m_Pending.CopyTo(0, m_Recorded, 0, count);
            m_Pending.Clear();
            m_RecordedCount = count;
            uploads = m_Recorded;
            return true;
        }

        // The copies the last Take recorded, once.
        public ReadOnlySpan<T> TakeRecorded()
        {
            var recorded = new ReadOnlySpan<T>(m_Recorded, 0, m_RecordedCount);
            m_RecordedCount = 0;
            return recorded;
        }
    }
}
