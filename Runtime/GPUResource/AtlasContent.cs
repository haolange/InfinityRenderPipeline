using System.Collections.Generic;

namespace InfinityTech.Rendering.GPUResource
{
    /// <summary>
    /// The content transaction of one region of a persistent atlas (a probe slot, a cookie block, a decal map slice): the
    /// version it holds, and the version a copy reserved this frame writes. A copy is pending until its pass is queued
    /// (produced), and its version becomes valid when the frame commits (P3). Queue acceptance overwrites the region, so a
    /// produced copy invalidates the old version even if the frame then fails; a failed camera returns an unproduced
    /// reservation so the next camera of the frame copies the same version.
    /// </summary>
    internal struct AtlasContent
    {
        private bool m_Valid;
        private uint m_UpdateCount;
        private TextureSourceState m_Source;
        private bool m_Pending;
        private bool m_Produced;
        private uint m_PendingUpdateCount;
        private TextureSourceState m_PendingSource;
        private int m_PendingFrame;

        public bool Valid => m_Valid;
        public bool Pending => m_Pending;

        // Whether the region holds this version, or a copy reserved this frame will write it. Realtime content is copied
        // every frame, so a committed version is never current for it.
        public bool IsCurrent(int frame, uint updateCount, in TextureSourceState source, bool realtime)
        {
            return m_Pending
                ? m_PendingFrame == frame && m_PendingUpdateCount == updateCount && m_PendingSource.Equals(source)
                : !realtime && m_Valid && m_UpdateCount == updateCount && m_Source.Equals(source);
        }

        public void Reserve(int frame, uint updateCount, in TextureSourceState source)
        {
            m_Pending = true;
            m_Produced = false;
            m_PendingUpdateCount = updateCount;
            m_PendingSource = source;
            m_PendingFrame = frame;
        }

        public void MarkProduced()
        {
            if (m_Pending)
            {
                m_Valid = false;
                m_Produced = true;
            }
        }

        public void DiscardUnproduced()
        {
            if (m_Pending && !m_Produced)
            {
                m_Pending = false;
            }
        }

        public void Commit()
        {
            if (!m_Pending)
            {
                return;
            }
            m_Valid = m_Produced;
            if (m_Produced)
            {
                m_UpdateCount = m_PendingUpdateCount;
                m_Source = m_PendingSource;
            }
            m_Pending = false;
            m_Produced = false;
        }

        public void Rollback()
        {
            if (!m_Pending)
            {
                return;
            }
            m_Valid = false;
            m_Pending = false;
            m_Produced = false;
        }

        public void Invalidate() => m_Valid = false;
    }

    // An atlas entry that carries its region's content transaction.
    internal interface IAtlasEntry
    {
        AtlasContent Content { get; set; }
    }

    // The frame-transaction steps over every entry of an atlas's table. scratch holds the keys while entries are rewritten.
    internal static class AtlasContentTable
    {
        public static void MarkProduced<TKey, TEntry>(Dictionary<TKey, TEntry> entries, in TKey key) where TEntry : struct, IAtlasEntry
        {
            if (entries.TryGetValue(key, out TEntry entry) && entry.Content.Pending)
            {
                AtlasContent content = entry.Content;
                content.MarkProduced();
                entry.Content = content;
                entries[key] = entry;
            }
        }

        public static void DiscardUnproduced<TKey, TEntry>(Dictionary<TKey, TEntry> entries, List<TKey> scratch) where TEntry : struct, IAtlasEntry
        {
            scratch.Clear();
            scratch.AddRange(entries.Keys);
            foreach (TKey key in scratch)
            {
                TEntry entry = entries[key];
                AtlasContent content = entry.Content;
                content.DiscardUnproduced();
                entry.Content = content;
                entries[key] = entry;
            }
        }

        public static void Commit<TKey, TEntry>(Dictionary<TKey, TEntry> entries, List<TKey> scratch) where TEntry : struct, IAtlasEntry
        {
            scratch.Clear();
            scratch.AddRange(entries.Keys);
            foreach (TKey key in scratch)
            {
                TEntry entry = entries[key];
                AtlasContent content = entry.Content;
                content.Commit();
                entry.Content = content;
                entries[key] = entry;
            }
        }

        public static void Rollback<TKey, TEntry>(Dictionary<TKey, TEntry> entries, List<TKey> scratch) where TEntry : struct, IAtlasEntry
        {
            scratch.Clear();
            scratch.AddRange(entries.Keys);
            foreach (TKey key in scratch)
            {
                TEntry entry = entries[key];
                AtlasContent content = entry.Content;
                content.Rollback();
                entry.Content = content;
                entries[key] = entry;
            }
        }

        public static void Invalidate<TKey, TEntry>(Dictionary<TKey, TEntry> entries, List<TKey> scratch) where TEntry : struct, IAtlasEntry
        {
            scratch.Clear();
            scratch.AddRange(entries.Keys);
            foreach (TKey key in scratch)
            {
                TEntry entry = entries[key];
                AtlasContent content = entry.Content;
                content.Invalidate();
                entry.Content = content;
                entries[key] = entry;
            }
        }
    }
}
