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
    /// The copies an atlas queued this frame and the batches recorded by each camera's pass: each batch keeps its own
    /// upload array and count until its queue observer marks it produced (MarkBatchProduced) or a discarded scope returns
    /// it to Pending (RequeueBatch). BeginFrame resets batch count so arrays reuse across frames without allocation.
    /// </summary>
    internal sealed class AtlasUploadQueue<TKey, TUpload> where TUpload : struct, IAtlasUpload<TKey>
    {
        private struct Batch
        {
            public TUpload[] uploads;
            public int count;
        }

        private readonly List<TUpload> m_Pending = new List<TUpload>();
        private readonly List<Batch> m_Batches = new List<Batch>(4);
        private int m_BatchCount;

        public List<TUpload> Pending => m_Pending;

        public void BeginFrame()
        {
            m_Pending.Clear();
            for (int i = 0; i < m_BatchCount; ++i)
            {
                Batch batch = m_Batches[i];
                if (batch.uploads != null)
                {
                    Array.Clear(batch.uploads, 0, batch.count);
                }
                batch.count = 0;
                m_Batches[i] = batch;
            }
            m_BatchCount = 0;
        }

        public bool Take(out TUpload[] uploads, out int count) => Take(out uploads, out count, out _);

        public bool Take(out TUpload[] uploads, out int count, out int batchIndex)
        {
            count = m_Pending.Count;
            if (count == 0)
            {
                uploads = null;
                batchIndex = -1;
                return false;
            }
            if (m_BatchCount == m_Batches.Count)
            {
                m_Batches.Add(default);
            }
            batchIndex = m_BatchCount++;
            Batch batch = m_Batches[batchIndex];
            if (batch.uploads == null || batch.uploads.Length < count)
            {
                int capacity = batch.uploads == null ? 4 : batch.uploads.Length;
                while (capacity < count)
                {
                    capacity *= 2;
                }
                batch.uploads = new TUpload[capacity];
            }
            m_Pending.CopyTo(0, batch.uploads, 0, count);
            m_Pending.Clear();
            batch.count = count;
            m_Batches[batchIndex] = batch;
            uploads = batch.uploads;
            return true;
        }

        // The pass of the copies the last Take recorded reached the queue, once: their regions are produced. A copy whose
        // source was destroyed wrote nothing, so its region keeps an unproduced reservation.
        public void MarkRecordedProduced<TEntry>(Dictionary<TKey, TEntry> entries) where TEntry : struct, IAtlasEntry
        {
            if (m_BatchCount > 0)
            {
                MarkBatchProduced(m_BatchCount - 1, entries);
            }
        }

        public void MarkBatchProduced<TEntry>(int batchIndex, Dictionary<TKey, TEntry> entries) where TEntry : struct, IAtlasEntry
        {
            if ((uint)batchIndex >= (uint)m_BatchCount)
            {
                return;
            }
            Batch batch = m_Batches[batchIndex];
            var recorded = new ReadOnlySpan<TUpload>(batch.uploads, 0, batch.count);
            batch.count = 0;
            m_Batches[batchIndex] = batch;
            foreach (TUpload upload in recorded)
            {
                if (upload.Source != null)
                {
                    AtlasContentTable.MarkProduced(entries, upload.Key);
                }
            }
        }

        // Returns a discarded pass's uploads to Pending so a later camera of the same frame still copies them.
        public void RequeueBatch(int batchIndex)
        {
            if ((uint)batchIndex >= (uint)m_BatchCount)
            {
                return;
            }
            Batch batch = m_Batches[batchIndex];
            for (int i = 0; i < batch.count; ++i)
            {
                m_Pending.Add(batch.uploads[i]);
            }
            batch.count = 0;
            m_Batches[batchIndex] = batch;
        }

        // An atlas is written in place. After a queue failure an accepted copy may still write its region, so the pending
        // state stays for frame completion to invalidate; otherwise the failed camera's reservations return.
        public void GraphFailed<TEntry>(bool queueUncertain, Dictionary<TKey, TEntry> entries, List<TKey> scratch) where TEntry : struct, IAtlasEntry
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
