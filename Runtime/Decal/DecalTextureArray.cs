using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Experimental.Rendering;
using InfinityTech.Core;
using InfinityTech.Rendering.GPUResource;

namespace InfinityTech.Rendering.Decal
{
    // The three texture arrays of clustered decals, one per decal material map.
    internal enum EDecalTextureChannel
    {
        BaseColor = 0,
        Normal = 1,
        Mask = 2,
    }

    // A decal map in one channel: the key of its slice.
    internal readonly struct DecalTextureKey : IEquatable<DecalTextureKey>
    {
        public readonly EDecalTextureChannel channel;
        public readonly ulong textureId;

        public DecalTextureKey(EDecalTextureChannel channel, ulong textureId)
        {
            this.channel = channel;
            this.textureId = textureId;
        }

        public bool Equals(DecalTextureKey other) => channel == other.channel && textureId == other.textureId;
        public override bool Equals(object obj) => obj is DecalTextureKey other && Equals(other);
        public override int GetHashCode() => HashCode.Combine((int)channel, textureId);
    }

    // A decal map that enters a slice: copied by DBufferPass (Shaders/Utility/DecalTextureCopy.shader, pass index = channel)
    // into every mip of the slice.
    internal struct DecalTextureUpload : IAtlasUpload<DecalTextureKey>
    {
        public DecalTextureKey key;
        public Texture source;
        public int slice;

        public DecalTextureKey Key => key;
        public Texture Source => source;
    }

    /// <summary>
    /// The maps of clustered decal materials in three persistent Texture2DArrays with fixed slices and full mip chains:
    /// base color (R8G8B8A8_SRGB), normal (R8G8_UNorm, tangent xy), mask (R8G8B8A8_UNorm). A map is keyed by its texture
    /// identity and copied when it enters a slice or its version changes (Texture.updateCount and TextureSourceState: a
    /// reimport can keep both identity and updateCount); the copy is raster, since an sRGB array cannot be a compute
    /// target. The copies follow the atlas content transaction (AtlasContent). Slices not used this frame are reused least
    /// recently used; a slice used this frame is never reclaimed in the same frame. An array is allocated at its full size
    /// only once a map of its channel took a slice; until then a one-texel array stands in, bound but never sampled (no
    /// record names a slice of it). Zero resolution or slots disables the arrays: every acquisition is refused.
    /// </summary>
    internal sealed class DecalTextureArray : IFrameTransaction, IDisposable
    {
        public const int ChannelCount = 3;
        // The arrays' shader bindings (Shaders/Library/DecalCluster.hlsl), also their history slots.
        public static readonly int[] ArrayIDs =
        {
            Shader.PropertyToID("SRV_DecalBaseColorArray"),
            Shader.PropertyToID("SRV_DecalNormalArray"),
            Shader.PropertyToID("SRV_DecalMaskArray"),
        };
        // History slots of the one-texel arrays bound before a channel has a map.
        private static readonly int[] s_UnusedArrayIDs =
        {
            Shader.PropertyToID("_DecalBaseColorArrayUnused"),
            Shader.PropertyToID("_DecalNormalArrayUnused"),
            Shader.PropertyToID("_DecalMaskArrayUnused"),
        };
        private static readonly GraphicsFormat[] s_Formats = { GraphicsFormat.R8G8B8A8_SRGB, GraphicsFormat.R8G8_UNorm, GraphicsFormat.R8G8B8A8_UNorm };
        private static readonly string[] s_Names = { "DecalBaseColorArray", "DecalNormalArray", "DecalMaskArray" };
        private static readonly string[] s_UnusedNames = { "DecalBaseColorArrayUnused", "DecalNormalArrayUnused", "DecalMaskArrayUnused" };

        private struct Entry : IAtlasEntry
        {
            public int slice;
            public int lastUsedFrame;
            private AtlasContent m_Content;

            public AtlasContent Content
            {
                get => m_Content;
                set => m_Content = value;
            }
        }

        private sealed class Channel
        {
            public readonly Stack<int> freeSlices = new Stack<int>();
            // A map of this channel took a slice since the arrays were configured: the full array exists.
            public bool used;
        }

        private readonly HistoryCache m_History;
        private readonly Dictionary<DecalTextureKey, Entry> m_Entries = new Dictionary<DecalTextureKey, Entry>();
        private readonly Channel[] m_Channels = { new Channel(), new Channel(), new Channel() };
        private readonly List<DecalTextureKey> m_Scratch = new List<DecalTextureKey>();
        private readonly AtlasUploadQueue<DecalTextureKey, DecalTextureUpload> m_Uploads = new AtlasUploadQueue<DecalTextureKey, DecalTextureUpload>();

        public int Resolution
        {
            get;
            private set;
        }
        public int SlotCount
        {
            get;
            private set;
        }
        public int MipCount
        {
            get;
            private set;
        } = 1;
        public bool Enabled => Resolution > 0 && SlotCount > 0;

        public DecalTextureArray(ResourcePool pool)
        {
            m_History = new HistoryCache(pool);
        }

        public void BeginFrame()
        {
            m_History.BeginFrame();
            m_Uploads.BeginFrame();
        }

        // Resolution 0 or no slots disables the arrays. Changing either empties them.
        public void Configure(int resolution, int slotCount)
        {
            resolution = resolution > 0 ? Mathf.ClosestPowerOfTwo(Mathf.Clamp(resolution, 16, 2048)) : 0;
            slotCount = Mathf.Clamp(slotCount, 0, 256);
            if (resolution == Resolution && slotCount == SlotCount)
            {
                return;
            }
            Resolution = resolution;
            SlotCount = slotCount;
            MipCount = resolution > 0 ? (int)Math.Log(resolution, 2) + 1 : 1;
            m_Entries.Clear();
            foreach (Channel channel in m_Channels)
            {
                channel.freeSlices.Clear();
                channel.used = false;
                for (int slice = slotCount - 1; slice >= 0; --slice)
                {
                    channel.freeSlices.Push(slice);
                }
            }
        }

        public TextureDescriptor ArrayDescriptor(EDecalTextureChannel channel)
        {
            var descriptor = new TextureDescriptor(Mathf.Max(1, Resolution), Mathf.Max(1, Resolution), Mathf.Max(1, SlotCount));
            descriptor.name = s_Names[(int)channel];
            descriptor.dimension = TextureDimension.Tex2DArray;
            descriptor.colorFormat = s_Formats[(int)channel];
            descriptor.depthStencilFormat = GraphicsFormat.None;
            descriptor.useMipMap = true;
            descriptor.autoGenerateMips = false;
            descriptor.filterMode = FilterMode.Trilinear;
            descriptor.wrapMode = TextureWrapMode.Repeat;
            return descriptor;
        }

        private static TextureDescriptor UnusedArrayDescriptor(EDecalTextureChannel channel)
        {
            var descriptor = new TextureDescriptor(1, 1, 1);
            descriptor.name = s_UnusedNames[(int)channel];
            descriptor.dimension = TextureDimension.Tex2DArray;
            descriptor.colorFormat = s_Formats[(int)channel];
            descriptor.depthStencilFormat = GraphicsFormat.None;
            return descriptor;
        }

        // The channel's array: full size once one of its maps took a slice, one texel before.
        public TextureHandle GetArray(EDecalTextureChannel channel)
        {
            Channel table = m_Channels[(int)channel];
            if (!table.used)
            {
                return m_History.GetTexture(s_UnusedArrayIDs[(int)channel], UnusedArrayDescriptor(channel));
            }
            TextureHandle arrayHandle = m_History.GetTexture(ArrayIDs[(int)channel], ArrayDescriptor(channel), out bool created);
            if (created)
            {
                InvalidateChannel(channel);
            }
            return arrayHandle;
        }

        // A new array holds none of the channel's maps.
        private void InvalidateChannel(EDecalTextureChannel channel)
        {
            m_Scratch.Clear();
            foreach (DecalTextureKey key in m_Entries.Keys)
            {
                if (key.channel == channel)
                {
                    m_Scratch.Add(key);
                }
            }
            foreach (DecalTextureKey key in m_Scratch)
            {
                Entry entry = m_Entries[key];
                AtlasContent content = entry.Content;
                content.Invalidate();
                entry.Content = content;
                m_Entries[key] = entry;
            }
        }

        // Slice of the map, queuing a copy when it is new or changed. False when disabled or every slice is in use this
        // frame.
        public bool Acquire(EDecalTextureChannel channel, Texture source, int frame, out int slice)
        {
            slice = -1;
            if (!Enabled)
            {
                return false;
            }
            Channel table = m_Channels[(int)channel];
            var key = new DecalTextureKey(channel, UnityEntityId.ToUInt64(source));
            if (!m_Entries.TryGetValue(key, out Entry entry))
            {
                if (!TryAllocate(channel, table, frame, out int freeSlice))
                {
                    return false;
                }
                entry = new Entry { slice = freeSlice };
            }

            entry.lastUsedFrame = frame;
            var sourceState = new TextureSourceState(source);
            AtlasContent content = entry.Content;
            if (!content.IsCurrent(frame, source.updateCount, sourceState, false))
            {
                content.Reserve(frame, source.updateCount, sourceState);
                m_Uploads.Pending.Add(new DecalTextureUpload { key = key, source = source, slice = entry.slice });
            }
            entry.Content = content;
            m_Entries[key] = entry;
            table.used = true;
            slice = entry.slice;
            return true;
        }

        private bool TryAllocate(EDecalTextureChannel channel, Channel table, int frame, out int slice)
        {
            if (table.freeSlices.Count > 0)
            {
                slice = table.freeSlices.Pop();
                return true;
            }
            slice = -1;
            bool found = false;
            DecalTextureKey victim = default;
            int oldest = int.MaxValue;
            foreach (KeyValuePair<DecalTextureKey, Entry> pair in m_Entries)
            {
                if (pair.Key.channel != channel || pair.Value.lastUsedFrame >= frame || pair.Value.Content.Pending)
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
            slice = m_Entries[victim].slice;
            m_Entries.Remove(victim);
            return true;
        }

        // Takes this camera's pending copies for its copy passes; each batch stays isolated until queued or discarded.
        public bool TakeUploads(out DecalTextureUpload[] uploads, out int count) => m_Uploads.Take(out uploads, out count);

        public bool TakeUploads(out DecalTextureUpload[] uploads, out int count, out int batchIndex) => m_Uploads.Take(out uploads, out count, out batchIndex);

        public void MarkRecordedProduced() => m_Uploads.MarkRecordedProduced(m_Entries);

        public void MarkBatchProduced(int batchIndex) => m_Uploads.MarkBatchProduced(batchIndex, m_Entries);

        public void RequeueBatch(int batchIndex) => m_Uploads.RequeueBatch(batchIndex);

        public void GraphFailed(bool queueUncertain) => m_Uploads.GraphFailed(queueUncertain, m_Entries, m_Scratch);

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

        public void FlushRetired(ResourceReuseFence fence) => m_History.FlushRetired(fence);

        public void Dispose()
        {
            m_History.Dispose();
            m_Entries.Clear();
        }
    }
}
