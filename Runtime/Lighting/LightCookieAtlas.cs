using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Experimental.Rendering;
using InfinityTech.Rendering.GPUResource;

namespace InfinityTech.Rendering.LightPipeline
{
    // How a cookie / IES texture is stored in the atlas.
    public enum ECookieLayout
    {
        // 2D texture copied as is (spot, directional, rect and disk cookies; 2D IES profiles).
        Projected = 0,
        // Cubemap re-projected to an octahedral square (point cookies; cube IES profiles).
        Octahedral = 1,
    }

    // Which channels of the source become the cookie color.
    public enum ECookieChannels
    {
        RGB = 0,
        // Alpha-only formats (Alpha8): alpha to RGB.
        Alpha = 1,
        // Single-channel formats (R8, R16, RFloat): red to RGB.
        Red = 2,
    }

    internal readonly struct CookieKey : IEquatable<CookieKey>
    {
        public readonly ulong textureId;
        public readonly ECookieLayout layout;

        public CookieKey(ulong textureId, ECookieLayout layout)
        {
            this.textureId = textureId;
            this.layout = layout;
        }

        public bool Equals(CookieKey other) => textureId == other.textureId && layout == other.layout;
        public override bool Equals(object obj) => obj is CookieKey other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(textureId, (int)layout);
    }

    // A texture copy the cookie pass records this frame.
    internal struct CookieUpload
    {
        public CookieKey key;
        public Texture source;
        public ECookieLayout layout;
        public ECookieChannels channels;
        public Vector2Int position;
        public int size;
    }

    /// <summary>
    /// Light cookie and IES atlas: one persistent RGBA8 texture with a full mip chain; textures live in power-of-two
    /// blocks (AtlasQuadAllocator) keyed by texture identity and layout, re-uploaded when the source contents change.
    /// Same transaction as the cached shadow atlas: an upload is pending until its pass is queued (MarkProduced) and
    /// committed with a submitted frame; a failed frame invalidates the blocks it wrote. Blocks of textures not used
    /// this frame are evicted least-recently-used when space runs out.
    /// </summary>
    internal sealed class LightCookieAtlas : IFrameTransaction, IDisposable
    {
        public static readonly int AtlasID = Shader.PropertyToID("_LightCookieAtlasTexture");
        public const int MinBlockSize = 16;

        struct Entry : IAtlasEntry
        {
            public Vector2Int position;
            public int size;
            public int lastUsedFrame;
            AtlasContent m_Content;

            public AtlasContent Content
            {
                get => m_Content;
                set => m_Content = value;
            }
        }

        readonly HistoryCache m_History;
        readonly Dictionary<CookieKey, Entry> m_Entries = new Dictionary<CookieKey, Entry>();
        readonly List<CookieKey> m_Scratch = new List<CookieKey>();
        readonly AtlasUploadQueue<CookieUpload> m_Uploads = new AtlasUploadQueue<CookieUpload>();
        AtlasQuadAllocator m_Allocator;

        public int AtlasSize
        {
            get;
            private set;
        }
        public int MaxBlockSize
        {
            get;
            private set;
        }
        public int MipCount => AtlasSize > 0 ? (int)Math.Log(AtlasSize, 2) + 1 : 1;
        public int EntryCount => m_Entries.Count;
        public bool Enabled => AtlasSize > 0;
        // Uploads recorded by Acquire this frame, consumed by the cookie pass.
        public List<CookieUpload> Uploads => m_Uploads.Pending;
        // Textures that did not fit this frame (Rendering Debugger).
        public int RejectedThisFrame
        {
            get;
            private set;
        }

        public void BeginFrame()
        {
            m_History.BeginFrame();
            m_Uploads.Pending.Clear();
            RejectedThisFrame = 0;
        }

        // A size of 0 disables cookies. Changing a size empties the atlas.
        public void Configure(int atlasSize, int maxBlockSize)
        {
            atlasSize = atlasSize > 0 ? Mathf.ClosestPowerOfTwo(Mathf.Max(atlasSize, MinBlockSize)) : 0;
            maxBlockSize = atlasSize > 0 ? Mathf.Clamp(Mathf.ClosestPowerOfTwo(Mathf.Max(maxBlockSize, MinBlockSize)), MinBlockSize, atlasSize) : 0;
            if (atlasSize == AtlasSize && maxBlockSize == MaxBlockSize)
            {
                return;
            }
            RecreateLayout(atlasSize, maxBlockSize);
        }

        // Runs only when the atlas size or block size changes: every packed cookie is forgotten with the old layout.
        void RecreateLayout(int atlasSize, int maxBlockSize)
        {
            AtlasSize = atlasSize;
            MaxBlockSize = maxBlockSize;
            m_Entries.Clear();
            m_Allocator = atlasSize > 0 ? new AtlasQuadAllocator(atlasSize, MinBlockSize) : null;
        }

        public TextureDescriptor AtlasDescriptor()
        {
            var descriptor = new TextureDescriptor(Mathf.Max(1, AtlasSize), Mathf.Max(1, AtlasSize));
            descriptor.name = "LightCookieAtlasTexture";
            descriptor.dimension = TextureDimension.Tex2D;
            descriptor.colorFormat = GraphicsFormat.R8G8B8A8_UNorm;
            descriptor.depthStencilFormat = GraphicsFormat.None;
            descriptor.enableRandomWrite = true;
            descriptor.useMipMap = true;
            descriptor.autoGenerateMips = false;
            descriptor.filterMode = FilterMode.Trilinear;
            descriptor.wrapMode = TextureWrapMode.Clamp;
            return descriptor;
        }

        public TextureHandle GetAtlas()
        {
            TextureHandle atlasHandle = m_History.GetTexture(AtlasID, AtlasDescriptor(), out bool created);
            if (created)
            {
                InvalidateAll();
            }
            return atlasHandle;
        }

        // Block size for a texture: its largest side (cube: twice the face size for the octahedral square), rounded
        // up to a power of two and clamped to [MinBlockSize, MaxBlockSize].
        public static int RequestedSize(int width, int height, ECookieLayout layout, int maxBlockSize)
        {
            int side = layout == ECookieLayout.Octahedral ? 2 * Mathf.Max(width, height) : Mathf.Max(width, height);
            return AtlasQuadAllocator.BlockSize(side, MinBlockSize, Mathf.Max(MinBlockSize, maxBlockSize));
        }

        // Uv rect (offset xy, scale zw) of the texture's block, queuing an upload when the block is new or stale.
        // Returns false when the atlas is disabled or full.
        public bool Acquire(Texture texture, ECookieLayout layout, ECookieChannels channels, ulong textureId, uint updateCount,
            int width, int height, int frame, out Vector4 uvRect)
        {
            uvRect = Vector4.zero;
            if (!Enabled)
            {
                return false;
            }
            var key = new CookieKey(textureId, layout);
            int size = RequestedSize(width, height, layout, MaxBlockSize);
            if (m_Entries.TryGetValue(key, out Entry entry) && entry.size != size)
            {
                m_Allocator.Free(entry.position, entry.size);
                m_Entries.Remove(key);
                entry = default;
            }
            if (!m_Entries.ContainsKey(key))
            {
                if (!TryAllocate(size, frame, out Vector2Int position))
                {
                    RejectedThisFrame++;
                    return false;
                }
                entry = new Entry { position = position, size = size };
            }

            entry.lastUsedFrame = frame;
            var source = new TextureSourceState(texture, width, height, (int)channels);
            AtlasContent content = entry.Content;
            if (!content.IsCurrent(frame, updateCount, source, false))
            {
                content.Reserve(frame, updateCount, source);
                if (texture != null)
                {
                    m_Uploads.Pending.Add(new CookieUpload { key = key, source = texture, layout = layout, channels = channels, position = entry.position, size = size });
                }
            }
            entry.Content = content;
            m_Entries[key] = entry;
            float inv = 1.0f / AtlasSize;
            uvRect = new Vector4(entry.position.x * inv, entry.position.y * inv, size * inv, size * inv);
            return true;
        }

        bool TryAllocate(int size, int frame, out Vector2Int position)
        {
            while (!m_Allocator.TryAllocate(size, out position))
            {
                // Evict the least recently used block not used this frame.
                bool found = false;
                CookieKey victim = default;
                int oldest = int.MaxValue;
                foreach (KeyValuePair<CookieKey, Entry> pair in m_Entries)
                {
                    if (pair.Value.lastUsedFrame >= frame || pair.Value.Content.Pending)
                    {
                        continue;
                    }
                    if (pair.Value.lastUsedFrame < oldest)
                    {
                        oldest = pair.Value.lastUsedFrame;
                        victim = pair.Key;
                        found = true;
                    }
                }
                if (!found)
                {
                    return false;
                }
                Entry evicted = m_Entries[victim];
                m_Allocator.Free(evicted.position, evicted.size);
                m_Entries.Remove(victim);
            }
            return true;
        }

        // Takes this camera's pending uploads for its cookie pass; the atlas keeps them for its queue observer.
        public bool TakeUploads(out CookieUpload[] uploads, out int count) => m_Uploads.Take(out uploads, out count);

        public void MarkProduced(CookieKey[] keys, int count)
        {
            for (int i = 0; i < count; ++i)
            {
                AtlasContentTable.MarkProduced(m_Entries, keys[i]);
            }
        }

        // Queue acceptance overwrites the recorded blocks: the old committed versions must not become reusable if a later
        // update is discarded before it reaches the queue.
        public void MarkRecordedProduced()
        {
            foreach (CookieUpload upload in m_Uploads.TakeRecorded())
            {
                AtlasContentTable.MarkProduced(m_Entries, upload.key);
            }
        }

        // The atlas is written in place. After a queue failure an accepted upload may still write a slot, so its pending
        // state stays for frame completion to invalidate; otherwise the failed camera's reservations return.
        public void CameraFailed(bool queueUncertain)
        {
            if (!queueUncertain)
            {
                DiscardUnproducedPending();
            }
        }

        // Recording can consume the upload list before any pass reaches its queue. A failed camera must
        // return those reservations so another camera can upload the same texture version this frame.
        // Keep committed contents and accepted production: neither was changed by an unqueued upload.
        public void DiscardUnproducedPending()
        {
            AtlasContentTable.DiscardUnproduced(m_Entries, m_Scratch);
            List<CookieUpload> pending = m_Uploads.Pending;
            for (int i = pending.Count - 1; i >= 0; --i)
            {
                if (!m_Entries.TryGetValue(pending[i].key, out Entry entry) || !entry.Content.Pending)
                {
                    pending.RemoveAt(i);
                }
            }
        }

        public void CommitFrame()
        {
            m_History.CommitFrame();
            AtlasContentTable.Commit(m_Entries, m_Scratch);
        }

        public void RollbackPending()
        {
            m_History.RollbackPending();
            AtlasContentTable.Rollback(m_Entries, m_Scratch);
        }

        public bool IsValid(in CookieKey key) => m_Entries.TryGetValue(key, out Entry entry) && entry.Content.Valid;

        public void InvalidateAll() => AtlasContentTable.Invalidate(m_Entries, m_Scratch);

        public void FlushRetired(ResourceReuseFence fence) => m_History.FlushRetired(fence);

        public LightCookieAtlas(ResourcePool pool)
        {
            m_History = new HistoryCache(pool);
        }

        public void Dispose()
        {
            m_History.Dispose();
            m_Entries.Clear();
        }
    }
}
