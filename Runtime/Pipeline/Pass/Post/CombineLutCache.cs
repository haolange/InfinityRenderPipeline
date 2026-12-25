using System;
using InfinityTech.Rendering.GPUResource;

namespace InfinityTech.Rendering.Pipeline
{
    internal sealed class CombineLutCache : IFrameTransaction, IDisposable
    {
        private readonly HistoryCache m_History;
        private CombineLutParameterDescriptor m_Key;
        private CombineLutParameterDescriptor m_PendingKey;
        private bool m_HasKey;
        private bool m_ProducedThisFrame;

        public CombineLutCache(ResourcePool pool)
        {
            m_History = new HistoryCache(pool);
        }

        public int RetiredQueuedCount => m_History.RetiredQueuedCount;

        public void BeginFrame()
        {
            m_History.BeginFrame();
            m_ProducedThisFrame = false;
        }

        public void Resolve(in CombineLutParameterDescriptor key, in TextureDescriptor descriptor, out TextureHandle textureHandle, out bool hit)
        {
            bool committedHit = m_HasKey && m_Key.Equals(key);
            bool pendingHit = m_ProducedThisFrame && m_PendingKey.Equals(key);
            hit = committedHit || pendingHit;

            if (committedHit && !pendingHit)
            {
                textureHandle = m_History.GetTexture(InfinityShaderIDs.CombineLookupTexture, descriptor);
                return;
            }

            textureHandle = m_History.GetWriteTexture(InfinityShaderIDs.CombineLookupTexture, descriptor);
            if (!pendingHit)
            {
                m_PendingKey = key;
            }
        }

        public void MarkProduced()
        {
            m_History.MarkProduced(InfinityShaderIDs.CombineLookupTexture);
            m_ProducedThisFrame = true;
        }

        public void CommitFrame()
        {
            m_History.CommitFrame();
            if (m_ProducedThisFrame)
            {
                m_Key = m_PendingKey;
                m_HasKey = true;
            }

            m_ProducedThisFrame = false;
        }

        // A camera-owned cache: a failed camera discards all of its pending writes.
        public void CameraFailed(bool queueUncertain) => RollbackPending();

        public void RollbackPending()
        {
            m_History.RollbackPending();
            m_ProducedThisFrame = false;
        }

        public void FlushRetired(ResourceReuseFence fence)
        {
            m_History.FlushRetired(fence);
        }

        public void Dispose() => Dispose(default);

        internal void Dispose(ResourceReuseFence fence)
        {
            m_History.Dispose(fence);
        }
    }
}
