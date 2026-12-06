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

    // A decal map that enters a slice: copied by DBufferPass (Shaders/Utility/DecalTextureCopy.shader, pass index = channel)
    // into every mip of the slice.
    internal struct DecalTextureUpload
    {
        public EDecalTextureChannel channel;
        public ulong key;
        public Texture source;
        public int slice;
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
        static readonly int[] s_UnusedArrayIDs =
        {
            Shader.PropertyToID("_DecalBaseColorArrayUnused"),
            Shader.PropertyToID("_DecalNormalArrayUnused"),
            Shader.PropertyToID("_DecalMaskArrayUnused"),
        };
        static readonly GraphicsFormat[] s_Formats = { GraphicsFormat.R8G8B8A8_SRGB, GraphicsFormat.R8G8_UNorm, GraphicsFormat.R8G8B8A8_UNorm };
        static readonly string[] s_Names = { "DecalBaseColorArray", "DecalNormalArray", "DecalMaskArray" };

        struct Entry : IAtlasEntry
        {
            public int slice;
            public int lastUsedFrame;
            AtlasContent m_Content;

            public AtlasContent Content
            {
                get => m_Content;
                set => m_Content = value;
            }
        }

        sealed class Channel
        {
            public readonly Dictionary<ulong, Entry> entries = new Dictionary<ulong, Entry>();
            public readonly Stack<int> freeSlices = new Stack<int>();
            // A map of this channel took a slice since the arrays were configured: the full array exists.
            public bool used;
        }

        readonly HistoryCache m_History;
        readonly Channel[] m_Channels = { new Channel(), new Channel(), new Channel() };
        readonly List<ulong> m_Scratch = new List<ulong>();
        readonly AtlasUploadQueue<DecalTextureUpload> m_Uploads = new AtlasUploadQueue<DecalTextureUpload>();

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
            m_Uploads.Pending.Clear();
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
            foreach (Channel channel in m_Channels)
            {
                channel.entries.Clear();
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

        static TextureDescriptor UnusedArrayDescriptor(EDecalTextureChannel channel)
        {
            var descriptor = new TextureDescriptor(1, 1, 1);
            descriptor.name = s_Names[(int)channel] + "Unused";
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
                AtlasContentTable.Invalidate(table.entries, m_Scratch);
            }
            return arrayHandle;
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
            ulong key = UnityEntityId.ToUInt64(source);
            if (!table.entries.TryGetValue(key, out Entry entry))
            {
                if (!TryAllocate(table, frame, out int freeSlice))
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
                m_Uploads.Pending.Add(new DecalTextureUpload { channel = channel, key = key, source = source, slice = entry.slice });
            }
            entry.Content = content;
            table.entries[key] = entry;
            table.used = true;
            slice = entry.slice;
            return true;
        }

        static bool TryAllocate(Channel table, int frame, out int slice)
        {
            if (table.freeSlices.Count > 0)
            {
                slice = table.freeSlices.Pop();
                return true;
            }
            slice = -1;
            bool found = false;
            ulong victim = 0;
            int oldest = int.MaxValue;
            foreach (KeyValuePair<ulong, Entry> pair in table.entries)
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
            slice = table.entries[victim].slice;
            table.entries.Remove(victim);
            return true;
        }

        // Takes this camera's pending copies for its copy passes; the arrays keep them for its queue observer.
        public bool TakeUploads(out DecalTextureUpload[] uploads, out int count) => m_Uploads.Take(out uploads, out count);

        public void MarkRecordedProduced()
        {
            foreach (DecalTextureUpload upload in m_Uploads.TakeRecorded())
            {
                // A map destroyed before its copy was recorded was not copied.
                if (upload.source != null)
                {
                    AtlasContentTable.MarkProduced(m_Channels[(int)upload.channel].entries, upload.key);
                }
            }
        }

        // The arrays are written in place. After a queue failure an accepted copy may still write a slice, so its pending
        // state stays for frame completion to invalidate; otherwise the failed camera's reservations return.
        public void CameraFailed(bool queueUncertain)
        {
            if (!queueUncertain)
            {
                DiscardUnproducedPending();
            }
        }

        // Recording consumes copies before queue acceptance. Unproduced reservations return after a camera fails so the
        // next camera can copy the same version this frame.
        void DiscardUnproducedPending()
        {
            foreach (Channel table in m_Channels)
            {
                AtlasContentTable.DiscardUnproduced(table.entries, m_Scratch);
            }
            List<DecalTextureUpload> pending = m_Uploads.Pending;
            for (int i = pending.Count - 1; i >= 0; --i)
            {
                DecalTextureUpload upload = pending[i];
                if (!m_Channels[(int)upload.channel].entries.TryGetValue(upload.key, out Entry entry) || !entry.Content.Pending)
                {
                    pending.RemoveAt(i);
                }
            }
        }

        public void CommitFrame()
        {
            m_History.CommitFrame();
            foreach (Channel table in m_Channels)
            {
                AtlasContentTable.Commit(table.entries, m_Scratch);
            }
        }

        public void RollbackPending()
        {
            m_History.RollbackPending();
            foreach (Channel table in m_Channels)
            {
                AtlasContentTable.Rollback(table.entries, m_Scratch);
            }
        }

        public void FlushRetired(ResourceReuseFence fence) => m_History.FlushRetired(fence);

        public void Dispose()
        {
            m_History.Dispose();
            foreach (Channel table in m_Channels)
            {
                table.entries.Clear();
            }
        }
    }
}
