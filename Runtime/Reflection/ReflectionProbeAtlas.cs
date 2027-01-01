using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Experimental.Rendering;
using InfinityTech.Rendering.GPUResource;

namespace InfinityTech.Rendering.Reflection
{
    // A probe's cube in the atlas: the probe and the texture it currently shows.
    internal readonly struct ProbeCubeKey : IEquatable<ProbeCubeKey>
    {
        public readonly ulong probeId;
        public readonly ulong textureId;

        public ProbeCubeKey(ulong probeId, ulong textureId)
        {
            this.probeId = probeId;
            this.textureId = textureId;
        }

        public bool Equals(ProbeCubeKey other) => probeId == other.probeId && textureId == other.textureId;
        public override bool Equals(object obj) => obj is ProbeCubeKey other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(probeId, textureId);
    }

    // Blending priority of reflection probes (list order of the probe index space): higher importance first, then the
    // smaller influence volume, so a local probe inside a larger one wins at equal importance.
    internal static class ReflectionProbePriority
    {
        public static float Volume(Bounds bounds) => bounds.size.x * bounds.size.y * bounds.size.z;

        public static int Compare(int importanceA, float volumeA, int importanceB, float volumeB)
        {
            if (importanceA != importanceB)
            {
                return importanceB.CompareTo(importanceA);
            }
            return volumeA.CompareTo(volumeB);
        }
    }

    internal struct ProbeCubeUpload : IAtlasUpload<ProbeCubeKey>
    {
        public ProbeCubeKey key;
        public Texture source;
        public RTHandle arrayHandle;
        public int slot;

        public ProbeCubeKey Key => key;
        public Texture Source => source;
    }

    /// <summary>
    /// GGX-prefiltered reflection probe cubes: one persistent Texture2DArray (6 slices per probe, CubemapFaceDirection
    /// layout, mip m = roughness m / (mipCount - 1)) with fixed slots. A baked or custom cube is filtered when it enters
    /// a slot or its contents, sampling format or Texture.updateCount changes. A realtime probe is filtered every frame
    /// it is visible (once per frame across cameras). Same transaction as the cookie atlas: filtering is pending until its
    /// pass is queued and the frame is submitted; a failed frame invalidates what it wrote. Slots of probes not used
    /// this frame are reused least-recently-used; a pinned slot (a registered raster reflection volume) is never
    /// reclaimed until its owner unpins or evicts it.
    /// </summary>
    internal sealed class ReflectionProbeAtlas : IFrameTransaction, IDisposable
    {
        public static readonly int AtlasID = Shader.PropertyToID("_ReflectionProbeAtlasTexture");

        private struct Entry : IAtlasEntry
        {
            public int slot;
            public bool pinned;
            public int lastUsedFrame;
            private AtlasContent m_Content;

            public AtlasContent Content
            {
                get => m_Content;
                set => m_Content = value;
            }
        }

        private readonly HistoryCache m_History;
        private readonly Dictionary<ProbeCubeKey, Entry> m_Entries = new Dictionary<ProbeCubeKey, Entry>();
        private readonly List<ProbeCubeKey> m_Scratch = new List<ProbeCubeKey>();
        private readonly Stack<int> m_FreeSlots = new Stack<int>();
        private readonly AtlasUploadQueue<ProbeCubeKey, ProbeCubeUpload> m_Uploads = new AtlasUploadQueue<ProbeCubeKey, ProbeCubeUpload>();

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
        public int MipCount => Resolution > 0 ? (int)Math.Log(Resolution, 2) + 1 : 1;
        public bool Enabled => Resolution > 0 && SlotCount > 0;
        public int EntryCount => m_Entries.Count;
        public int RejectedThisFrame
        {
            get;
            private set;
        }

        public void BeginFrame()
        {
            m_History.BeginFrame();
            m_Uploads.BeginFrame();
            RejectedThisFrame = 0;
        }

        // Resolution 0 or no slots disables probes. Changing either empties the atlas.
        public void Configure(int resolution, int slotCount)
        {
            resolution = resolution > 0 ? Mathf.ClosestPowerOfTwo(Mathf.Clamp(resolution, 16, 1024)) : 0;
            slotCount = Mathf.Clamp(slotCount, 0, 340);
            if (resolution == Resolution && slotCount == SlotCount)
            {
                return;
            }
            Resolution = resolution;
            SlotCount = slotCount;
            m_Entries.Clear();
            m_FreeSlots.Clear();
            for (int slot = slotCount - 1; slot >= 0; --slot)
            {
                m_FreeSlots.Push(slot);
            }
        }

        public TextureDescriptor AtlasDescriptor()
        {
            var descriptor = new TextureDescriptor(Mathf.Max(1, Resolution), Mathf.Max(1, Resolution), Mathf.Max(6, 6 * SlotCount));
            descriptor.name = "ReflectionProbeAtlasTexture";
            descriptor.dimension = TextureDimension.Tex2DArray;
            descriptor.colorFormat = GraphicsFormat.R16G16B16A16_SFloat;
            descriptor.depthStencilFormat = GraphicsFormat.None;
            descriptor.enableRandomWrite = true;
            descriptor.useMipMap = true;
            descriptor.autoGenerateMips = false;
            descriptor.filterMode = FilterMode.Trilinear;
            descriptor.wrapMode = TextureWrapMode.Clamp;
            return descriptor;
        }

        // One luminance L1 reference per atlas slot, published by the same upload batch.
        internal BufferHandle GetMoments()
        {
            var descriptor = new BufferDescriptor(SlotCount, 4 * sizeof(float), GraphicsBuffer.Target.Structured)
            {
                name = "ReflectionProbeMoments"
            };
            return m_History.GetBuffer(ReflectionShaderIDs.ProbeMoments, descriptor);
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

        // Slot of the probe's cube, queuing a filter pass when it is new, changed or realtime. False when disabled or
        // every slot is in use this frame or pinned. A pinned entry keeps its slot across frames.
        public bool Acquire(in ProbeCubeKey key, Texture source, uint updateCount, bool realtime, bool pinned, int frame, out int slot)
        {
            return Acquire(new ProbeCubeUpload { key = key, source = source }, updateCount, realtime, pinned, frame, out slot);
        }

        internal bool AcquireProduced(in ProbeCubeKey key, RTHandle arrayHandle, uint version, int frame, out int slot)
        {
            return Acquire(new ProbeCubeUpload { key = key, source = arrayHandle.rt, arrayHandle = arrayHandle },
                version, false, false, frame, out slot);
        }

        private bool Acquire(ProbeCubeUpload upload, uint updateCount, bool realtime, bool pinned, int frame, out int slot)
        {
            ProbeCubeKey key = upload.key;
            Texture source = upload.source;
            slot = -1;
            if (!Enabled)
            {
                return false;
            }
            if (!m_Entries.TryGetValue(key, out Entry entry))
            {
                if (!TryAllocate(frame, out int freeSlot))
                {
                    RejectedThisFrame++;
                    return false;
                }
                entry = new Entry { slot = freeSlot };
            }

            entry.lastUsedFrame = frame;
            entry.pinned = pinned;
            var sourceState = new TextureSourceState(source);
            AtlasContent content = entry.Content;
            if (!content.IsCurrent(frame, updateCount, sourceState, realtime))
            {
                content.Reserve(frame, updateCount, sourceState);
                if (source != null)
                {
                    upload.slot = entry.slot;
                    m_Uploads.Pending.Add(upload);
                }
            }
            entry.Content = content;
            m_Entries[key] = entry;
            slot = entry.slot;
            return true;
        }

        private bool TryAllocate(int frame, out int slot)
        {
            if (m_FreeSlots.Count > 0)
            {
                slot = m_FreeSlots.Pop();
                return true;
            }
            slot = -1;
            bool found = false;
            ProbeCubeKey victim = default;
            int oldest = int.MaxValue;
            foreach (KeyValuePair<ProbeCubeKey, Entry> pair in m_Entries)
            {
                if (pair.Value.lastUsedFrame >= frame || pair.Value.Content.Pending || pair.Value.pinned)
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
            slot = m_Entries[victim].slot;
            m_Entries.Remove(victim);
            return true;
        }

        // Lets least-recently-used reuse reclaim the probe's pinned slots once they go unused (a volume whose cube changed).
        public void Unpin(ulong probeId)
        {
            m_Scratch.Clear();
            foreach (KeyValuePair<ProbeCubeKey, Entry> pair in m_Entries)
            {
                if (pair.Key.probeId == probeId && pair.Value.pinned)
                {
                    m_Scratch.Add(pair.Key);
                }
            }
            for (int i = 0; i < m_Scratch.Count; ++i)
            {
                Entry entry = m_Entries[m_Scratch[i]];
                entry.pinned = false;
                m_Entries[m_Scratch[i]] = entry;
            }
        }

        // Immediately frees committed slots belonging to an unloaded or destroyed dynamic/realtime probe.
        // Shared static cubemap entries (probeId == 0) remain resident until LRU pressure evicts them.
        public int EvictProbe(ulong probeId)
        {
            if (probeId == 0ul || m_Entries.Count == 0)
            {
                return 0;
            }

            m_Scratch.Clear();
            foreach (KeyValuePair<ProbeCubeKey, Entry> pair in m_Entries)
            {
                if (pair.Key.probeId == probeId && !pair.Value.Content.Pending)
                {
                    m_Scratch.Add(pair.Key);
                }
            }
            for (int i = 0; i < m_Scratch.Count; ++i)
            {
                ProbeCubeKey key = m_Scratch[i];
                int freedSlot = m_Entries[key].slot;
                m_Entries.Remove(key);
                m_FreeSlots.Push(freedSlot);
            }
            return m_Scratch.Count;
        }

        // Takes this camera's pending filters for its filter pass; each batch stays isolated until queued or discarded.
        public bool TakeUploads(out ProbeCubeUpload[] uploads, out int count) => m_Uploads.Take(out uploads, out count);

        public bool TakeUploads(out ProbeCubeUpload[] uploads, out int count, out int batchIndex) => m_Uploads.Take(out uploads, out count, out batchIndex);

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

        public bool IsValid(in ProbeCubeKey key) => m_Entries.TryGetValue(key, out Entry entry) && entry.Content.Valid;

        public void InvalidateAll() => AtlasContentTable.Invalidate(m_Entries, m_Scratch);

        public void FlushRetired(ResourceReuseFence fence) => m_History.FlushRetired(fence);

        public ReflectionProbeAtlas(ResourcePool pool)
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
