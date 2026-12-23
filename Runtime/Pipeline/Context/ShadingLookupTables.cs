using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Experimental.Rendering;
using InfinityTech.Rendering.GPUResource;

namespace InfinityTech.Rendering.Pipeline
{
    // The shading look-up tables of Shaders/Library/Shading/ShadingLookup.hlsl and the diffusion profile records that the
    // pre-integrated skin table, pre-integrated shading and screen-space scattering read. The DFG table is produced once;
    // the profile buffer and the skin table again whenever the asset's profile records change. ShadingLookupPass writes
    // pending history targets; the frame commits them (P3), and a later camera of the same frame reads the pending ones.
    internal sealed class ShadingLookupTables : IFrameTransaction, IDisposable
    {
        // SHADING_LOOKUP_SIZE and PRE_INTEGRATED_SKIN_SIZE of ShadingLookup.hlsl.
        internal const int LookupSize = 128;
        internal const int PreIntegratedSkinSize = 128;
        // [0, 1] directional albedos (R19).
        internal const GraphicsFormat LookupFormat = GraphicsFormat.R16G16B16A16_UNorm;
        internal const string LookupName = "ShadingLookup";
        internal const string PreIntegratedSkinName = "PreIntegratedSkin";
        internal const string DiffusionProfilesName = "DiffusionProfiles";

        private readonly HistoryCache m_History;
        private DiffusionProfileRecord[] m_Records = Array.Empty<DiffusionProfileRecord>();
        private DiffusionProfileRecord[] m_PendingRecords = Array.Empty<DiffusionProfileRecord>();
        private bool m_HasLookup;
        private bool m_HasProfiles;
        private bool m_LookupProducedThisFrame;
        private bool m_ProfilesProducedThisFrame;

        public ShadingLookupTables(ResourcePool pool)
        {
            m_History = new HistoryCache(pool);
        }

        public int RetiredQueuedCount => m_History.RetiredQueuedCount;

        // The profile slots a frame uploads: one per asset entry, at least one so every reader binds a valid buffer. An
        // empty slot has zero scatter distance, which scatters nothing.
        internal static int ProfileSlotCount(DiffusionProfile[] profiles) => Math.Max(1, profiles != null ? profiles.Length : 0);

        internal static TextureDescriptor LookupDescriptor()
            => TextureDescriptor.Create2D(LookupName, LookupSize, LookupSize, LookupFormat, ETextureSizingDomain.Exact);

        internal static TextureDescriptor PreIntegratedSkinDescriptor(int slotCount)
        {
            TextureDescriptor descriptor = TextureDescriptor.Create2D(PreIntegratedSkinName, PreIntegratedSkinSize, PreIntegratedSkinSize, LookupFormat, ETextureSizingDomain.Exact);
            descriptor.dimension = TextureDimension.Tex2DArray;
            descriptor.slices = slotCount;
            return descriptor;
        }

        internal static BufferDescriptor DiffusionProfilesDescriptor(int slotCount)
            => new BufferDescriptor(slotCount, System.Runtime.InteropServices.Marshal.SizeOf<DiffusionProfileRecord>()) { name = DiffusionProfilesName };

        public void BeginFrame()
        {
            m_History.BeginFrame();
            m_LookupProducedThisFrame = false;
            m_ProfilesProducedThisFrame = false;
        }

        // The DFG table depends on nothing but the shader: once committed it stays.
        public void ResolveLookup(out TextureHandle lookupHandle, out bool hit)
        {
            TextureDescriptor descriptor = LookupDescriptor();
            if (m_HasLookup)
            {
                lookupHandle = m_History.GetTexture(InfinityShaderIDs.ShadingLookup, descriptor);
                hit = true;
                return;
            }
            lookupHandle = m_History.GetWriteTexture(InfinityShaderIDs.ShadingLookup, descriptor);
            hit = m_LookupProducedThisFrame;
        }

        public void MarkLookupProduced()
        {
            m_History.MarkProduced(InfinityShaderIDs.ShadingLookup);
            m_LookupProducedThisFrame = true;
        }

        // The profile buffer and the skin table built from it, keyed by the records the asset's profiles give now.
        // records is what a producing pass uploads; it is replaced, never written, once handed out.
        public void ResolveProfiles(DiffusionProfile[] profiles, out BufferHandle profileBufferHandle, out TextureHandle skinHandle,
            out DiffusionProfileRecord[] records, out bool hit)
        {
            bool committedHit = m_HasProfiles && Matches(m_Records, profiles);
            bool pendingHit = m_ProfilesProducedThisFrame && Matches(m_PendingRecords, profiles);
            if (m_ProfilesProducedThisFrame && !pendingHit)
            {
                m_History.DiscardPending(InfinityShaderIDs.DiffusionProfiles);
                m_History.DiscardPending(InfinityShaderIDs.PreIntegratedSkin);
                m_ProfilesProducedThisFrame = false;
            }
            hit = committedHit || pendingHit;

            int slotCount = ProfileSlotCount(profiles);
            BufferDescriptor bufferDescriptor = DiffusionProfilesDescriptor(slotCount);
            TextureDescriptor skinDescriptor = PreIntegratedSkinDescriptor(slotCount);
            if (committedHit && !pendingHit)
            {
                profileBufferHandle = m_History.GetBuffer(InfinityShaderIDs.DiffusionProfiles, bufferDescriptor);
                skinHandle = m_History.GetTexture(InfinityShaderIDs.PreIntegratedSkin, skinDescriptor);
                records = m_Records;
                return;
            }

            profileBufferHandle = m_History.GetWriteBuffer(InfinityShaderIDs.DiffusionProfiles, bufferDescriptor);
            skinHandle = m_History.GetWriteTexture(InfinityShaderIDs.PreIntegratedSkin, skinDescriptor);
            if (!pendingHit)
            {
                m_PendingRecords = RebuildRecords(profiles, slotCount);
            }
            records = m_PendingRecords;
        }

        public void MarkProfilesProduced()
        {
            m_History.MarkProduced(InfinityShaderIDs.DiffusionProfiles);
            m_History.MarkProduced(InfinityShaderIDs.PreIntegratedSkin);
            m_ProfilesProducedThisFrame = true;
        }

        private static DiffusionProfileRecord SlotRecord(DiffusionProfile[] profiles, int slot)
            => profiles != null && slot < profiles.Length && profiles[slot] != null ? profiles[slot].ToRecord() : default;

        private static bool Matches(DiffusionProfileRecord[] records, DiffusionProfile[] profiles)
        {
            if (records.Length != ProfileSlotCount(profiles))
            {
                return false;
            }
            for (int slot = 0; slot < records.Length; ++slot)
            {
                DiffusionProfileRecord record = SlotRecord(profiles, slot);
                if (!record.scatterAlbedoDistance.Equals(records[slot].scatterAlbedoDistance) || !record.parameters.Equals(records[slot].parameters))
                {
                    return false;
                }
            }
            return true;
        }

        // Allocates at profile-change rate only.
        private static DiffusionProfileRecord[] RebuildRecords(DiffusionProfile[] profiles, int slotCount)
        {
            var records = new DiffusionProfileRecord[slotCount];
            for (int slot = 0; slot < slotCount; ++slot)
            {
                records[slot] = SlotRecord(profiles, slot);
            }
            return records;
        }

        public void CommitFrame()
        {
            m_History.CommitFrame();
            if (m_LookupProducedThisFrame)
            {
                m_HasLookup = true;
            }
            if (m_ProfilesProducedThisFrame)
            {
                m_Records = m_PendingRecords;
                m_HasProfiles = true;
            }
            m_LookupProducedThisFrame = false;
            m_ProfilesProducedThisFrame = false;
        }

        // Writes land in pending targets, never in committed ones, so dropping what no queued pass produced is safe even
        // when the queue is uncertain; another camera's production stays pending.
        public void CameraFailed(bool queueUncertain) => m_History.DiscardUnproducedPending();

        public void RollbackPending()
        {
            m_History.RollbackPending();
            m_LookupProducedThisFrame = false;
            m_ProfilesProducedThisFrame = false;
        }

        public void FlushRetired(ResourceReuseFence fence)
        {
            m_History.FlushRetired(fence);
        }

        public void Dispose()
        {
            m_History.Dispose();
        }
    }
}
