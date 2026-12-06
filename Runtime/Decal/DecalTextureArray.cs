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
    /// identity and copied when it enters a slice or its Texture.updateCount changes; the copy is raster, since an sRGB
    /// array cannot be a compute target. Same transaction as the probe atlas: a copy is pending until its pass is queued and
    /// the frame is submitted; a failed camera returns its reservations and a failed frame invalidates what it wrote.
    /// Slices not used this frame are reused least recently used; a slice used this frame is never reclaimed in the same
    /// frame. Zero resolution or slots disables the arrays: every acquisition is refused.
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
        static readonly GraphicsFormat[] s_Formats = { GraphicsFormat.R8G8B8A8_SRGB, GraphicsFormat.R8G8_UNorm, GraphicsFormat.R8G8B8A8_UNorm };
        static readonly string[] s_Names = { "DecalBaseColorArray", "DecalNormalArray", "DecalMaskArray" };

        struct Entry
        {
            public int slice;
            public bool valid;
            public uint updateCount;
            public int lastUsedFrame;
            public bool pending;
            public bool produced;
            public uint pendingUpdateCount;
            public int pendingFrame;
        }

        sealed class Channel
        {
            public readonly Dictionary<ulong, Entry> entries = new Dictionary<ulong, Entry>();
            public readonly Stack<int> freeSlices = new Stack<int>();
        }

        readonly HistoryCache m_History;
        readonly Channel[] m_Channels = { new Channel(), new Channel(), new Channel() };
        readonly List<ulong> m_Scratch = new List<ulong>();
        readonly List<DecalTextureUpload> m_Uploads = new List<DecalTextureUpload>();
        DecalTextureUpload[] m_Recorded;
        int m_RecordedCount;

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
            m_Uploads.Clear();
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

        public TextureHandle GetArray(EDecalTextureChannel channel)
        {
            TextureHandle arrayHandle = m_History.GetTexture(ArrayIDs[(int)channel], ArrayDescriptor(channel), out bool created);
            if (created)
            {
                InvalidateAll(m_Channels[(int)channel]);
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
            uint updateCount = source.updateCount;
            bool current = entry.pending
                ? entry.pendingFrame == frame && entry.pendingUpdateCount == updateCount
                : entry.valid && entry.updateCount == updateCount;
            if (!current)
            {
                entry.pending = true;
                entry.produced = false;
                entry.pendingUpdateCount = updateCount;
                entry.pendingFrame = frame;
                m_Uploads.Add(new DecalTextureUpload { channel = channel, key = key, source = source, slice = entry.slice });
            }
            table.entries[key] = entry;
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
                if (pair.Value.lastUsedFrame >= frame || pair.Value.pending)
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

        // Copies this camera's pending uploads into the recorded scratch and clears the list. The scratch grows by
        // doubling and is reused by the next camera after this camera's queue observer has run.
        public bool TakeUploads(out DecalTextureUpload[] uploads, out int count)
        {
            count = m_Uploads.Count;
            if (count == 0)
            {
                uploads = null;
                return false;
            }
            EnsureRecordedCapacity(count);
            m_Uploads.CopyTo(0, m_Recorded, 0, count);
            m_Uploads.Clear();
            m_RecordedCount = count;
            uploads = m_Recorded;
            return true;
        }

        void EnsureRecordedCapacity(int count)
        {
            if (m_Recorded != null && m_Recorded.Length >= count)
            {
                return;
            }
            int capacity = m_Recorded == null ? 4 : m_Recorded.Length;
            while (capacity < count)
            {
                capacity *= 2;
            }
            m_Recorded = new DecalTextureUpload[capacity];
        }

        public void MarkRecordedProduced()
        {
            int count = m_RecordedCount;
            m_RecordedCount = 0;
            for (int i = 0; i < count; ++i)
            {
                DecalTextureUpload upload = m_Recorded[i];
                // A map destroyed before its copy was recorded was not copied.
                if (upload.source == null)
                {
                    continue;
                }
                Channel table = m_Channels[(int)upload.channel];
                if (table.entries.TryGetValue(upload.key, out Entry entry) && entry.pending)
                {
                    entry.valid = false;
                    entry.produced = true;
                    table.entries[upload.key] = entry;
                }
            }
        }

        public void CameraFailed(bool queueUncertain)
        {
            if (!queueUncertain)
            {
                DiscardUnproducedPending();
            }
        }

        // Recording consumes uploads before queue acceptance. Unproduced reservations return after a camera fails so the
        // next camera can copy the same version this frame.
        public void DiscardUnproducedPending()
        {
            foreach (Channel table in m_Channels)
            {
                m_Scratch.Clear();
                m_Scratch.AddRange(table.entries.Keys);
                foreach (ulong key in m_Scratch)
                {
                    Entry entry = table.entries[key];
                    if (entry.pending && !entry.produced)
                    {
                        entry.pending = false;
                        table.entries[key] = entry;
                    }
                }
            }
            for (int i = m_Uploads.Count - 1; i >= 0; --i)
            {
                DecalTextureUpload upload = m_Uploads[i];
                if (!m_Channels[(int)upload.channel].entries.TryGetValue(upload.key, out Entry entry) || !entry.pending)
                {
                    m_Uploads.RemoveAt(i);
                }
            }
        }

        public void CommitFrame()
        {
            m_History.CommitFrame();
            foreach (Channel table in m_Channels)
            {
                m_Scratch.Clear();
                m_Scratch.AddRange(table.entries.Keys);
                foreach (ulong key in m_Scratch)
                {
                    Entry entry = table.entries[key];
                    if (!entry.pending)
                    {
                        continue;
                    }
                    entry.valid = entry.produced;
                    if (entry.produced)
                    {
                        entry.updateCount = entry.pendingUpdateCount;
                    }
                    entry.pending = false;
                    entry.produced = false;
                    table.entries[key] = entry;
                }
            }
        }

        public void RollbackPending()
        {
            m_History.RollbackPending();
            foreach (Channel table in m_Channels)
            {
                m_Scratch.Clear();
                m_Scratch.AddRange(table.entries.Keys);
                foreach (ulong key in m_Scratch)
                {
                    Entry entry = table.entries[key];
                    if (!entry.pending)
                    {
                        continue;
                    }
                    entry.valid = false;
                    entry.pending = false;
                    entry.produced = false;
                    table.entries[key] = entry;
                }
            }
        }

        void InvalidateAll(Channel table)
        {
            m_Scratch.Clear();
            m_Scratch.AddRange(table.entries.Keys);
            foreach (ulong key in m_Scratch)
            {
                Entry entry = table.entries[key];
                entry.valid = false;
                table.entries[key] = entry;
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
