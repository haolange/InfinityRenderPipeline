using System;
using System.Collections.Generic;
using UnityEngine;

namespace InfinityTech.Rendering.GPUResource
{
    // A copy queued into one region of an atlas: the key of the region's entry and the texture it copies. A copy pass
    // skips a source destroyed since it was acquired.
    internal interface IAtlasUpload<TKey>
    {
        TKey Key { get; }
        Texture Source { get; }
    }

    /// <summary>
    /// The copies an atlas queued this frame and the ones a camera's recording took: that camera's queue observer marks
    /// them produced after recording (MarkRecordedProduced), a failed camera returns its reservations (DiscardUnproduced),
    /// and the next camera's Take reuses the array, which grows by doubling.
    /// </summary>
    internal sealed class AtlasUploadQueue<TKey, TUpload> where TUpload : struct, IAtlasUpload<TKey>
    {
        private readonly List<TUpload> m_Pending = new List<TUpload>();
        private TUpload[] m_Recorded;
        private int m_RecordedCount;

        public List<TUpload> Pending => m_Pending;

        public bool Take(out TUpload[] uploads, out int count)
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
                m_Recorded = new TUpload[capacity];
            }
            m_Pending.CopyTo(0, m_Recorded, 0, count);
            m_Pending.Clear();
            m_RecordedCount = count;
            uploads = m_Recorded;
            return true;
        }

        // The pass of the copies the last Take recorded reached the queue, once: their regions are produced. A copy whose
        // source was destroyed wrote nothing, so its region keeps an unproduced reservation.
        public void MarkRecordedProduced<TEntry>(Dictionary<TKey, TEntry> entries) where TEntry : struct, IAtlasEntry
        {
            var recorded = new ReadOnlySpan<TUpload>(m_Recorded, 0, m_RecordedCount);
            m_RecordedCount = 0;
            foreach (TUpload upload in recorded)
            {
                if (upload.Source != null)
                {
                    AtlasContentTable.MarkProduced(entries, upload.Key);
                }
            }
        }

        // An atlas is written in place. After a queue failure an accepted copy may still write its region, so the pending
        // state stays for frame completion to invalidate; otherwise the failed camera's reservations return.
        public void CameraFailed<TEntry>(bool queueUncertain, Dictionary<TKey, TEntry> entries, List<TKey> scratch) where TEntry : struct, IAtlasEntry
        {
            if (!queueUncertain)
            {
                DiscardUnproduced(entries, scratch);
            }
        }

        // Recording consumes copies before queue acceptance. After a camera fails, its unproduced reservations return and
        // the queued copies whose region is no longer pending leave the queue, so the next camera of the frame copies the
        // same versions; committed contents and accepted production stay.
        private void DiscardUnproduced<TEntry>(Dictionary<TKey, TEntry> entries, List<TKey> scratch) where TEntry : struct, IAtlasEntry
        {
            AtlasContentTable.DiscardUnproduced(entries, scratch);
            for (int i = m_Pending.Count - 1; i >= 0; --i)
            {
                if (!entries.TryGetValue(m_Pending[i].Key, out TEntry entry) || !entry.Content.Pending)
                {
                    m_Pending.RemoveAt(i);
                }
            }
        }
    }
}
