using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Experimental.Rendering;
using InfinityTech.Rendering.GPUResource;

namespace InfinityTech.Rendering.Pipeline
{
    internal sealed class AtmosphereSharedCache : IFrameTransaction, IDisposable
    {
        private readonly HistoryCache m_History;
        private AtmosphereParameter m_SharedKey;
        private AtmosphereParameter m_PendingSharedKey;
        private AtmosphereIBLKey m_IBLKey;
        private AtmosphereIBLKey m_PendingIBLKey;
        private PreviewIBLKey m_PreviewIBLKey;
        private PreviewIBLKey m_PendingPreviewIBLKey;
        private CustomSkyIBLKey m_CustomSkyIBLKey;
        private CustomSkyIBLKey m_PendingCustomSkyIBLKey;
        private bool m_HasShared;
        private bool m_HasIBL;
        private bool m_HasPreviewIBL;
        private bool m_HasCustomSkyIBL;
        private bool m_SharedProducedThisFrame;
        private bool m_IBLProducedThisFrame;
        private bool m_PreviewIBLProducedThisFrame;
        private bool m_CustomSkyIBLProducedThisFrame;

        public AtmosphereSharedCache(ResourcePool pool)
        {
            m_History = new HistoryCache(pool);
        }

        public int RetiredQueuedCount => m_History.RetiredQueuedCount;

        public void BeginFrame()
        {
            m_History.BeginFrame();
            m_SharedProducedThisFrame = false;
            m_IBLProducedThisFrame = false;
            m_PreviewIBLProducedThisFrame = false;
            m_CustomSkyIBLProducedThisFrame = false;
        }

        public void ResolveShared(
            in AtmosphereParameter key,
            in TextureDescriptor transmittanceDescriptor,
            in TextureDescriptor multiScatterDescriptor,
            out TextureHandle transmittanceHandle,
            out TextureHandle multiScatterHandle,
            out bool hit)
        {
            bool committedHit = m_HasShared && m_SharedKey.Equals(key);
            bool pendingHit = m_SharedProducedThisFrame && m_PendingSharedKey.Equals(key);
            if (m_SharedProducedThisFrame && !pendingHit)
            {
                m_History.DiscardPending(InfinityShaderIDs.AtmosphereTransmittanceLUT);
                m_History.DiscardPending(InfinityShaderIDs.AtmosphereMultiScatteringLUT);
                m_SharedProducedThisFrame = false;
            }
            hit = committedHit || pendingHit;

            if (committedHit && !pendingHit)
            {
                transmittanceHandle = m_History.GetTexture(InfinityShaderIDs.AtmosphereTransmittanceLUT, transmittanceDescriptor);
                multiScatterHandle = m_History.GetTexture(InfinityShaderIDs.AtmosphereMultiScatteringLUT, multiScatterDescriptor);
                return;
            }

            transmittanceHandle = m_History.GetWriteTexture(InfinityShaderIDs.AtmosphereTransmittanceLUT, transmittanceDescriptor);
            multiScatterHandle = m_History.GetWriteTexture(InfinityShaderIDs.AtmosphereMultiScatteringLUT, multiScatterDescriptor);
            if (!pendingHit)
            {
                m_PendingSharedKey = key;
            }
        }

        public void MarkSharedProduced()
        {
            m_History.MarkProduced(InfinityShaderIDs.AtmosphereTransmittanceLUT);
            m_History.MarkProduced(InfinityShaderIDs.AtmosphereMultiScatteringLUT);
            m_SharedProducedThisFrame = true;
        }

        public void ResolveIBL(
            in AtmosphereIBLKey key,
            in TextureDescriptor cubemapDescriptor,
            in TextureDescriptor prefilterDescriptor,
            in BufferDescriptor shDescriptor,
            out TextureHandle cubemapHandle,
            out TextureHandle prefilterHandle,
            out BufferHandle shCoefficientsHandle,
            out bool hit)
        {
            bool committedHit = m_HasIBL && m_IBLKey.Equals(key);
            bool pendingHit = m_IBLProducedThisFrame && m_PendingIBLKey.Equals(key);
            if (m_IBLProducedThisFrame && !pendingHit)
            {
                m_History.DiscardPending(InfinityShaderIDs.AtmosphereCubemap);
                m_History.DiscardPending(InfinityShaderIDs.AtmosphereGGXPrefilter);
                m_History.DiscardPending(InfinityShaderIDs.AtmosphereSkySH);
                m_IBLProducedThisFrame = false;
            }
            hit = committedHit || pendingHit;

            if (committedHit && !pendingHit)
            {
                cubemapHandle = m_History.GetTexture(InfinityShaderIDs.AtmosphereCubemap, cubemapDescriptor);
                prefilterHandle = m_History.GetTexture(InfinityShaderIDs.AtmosphereGGXPrefilter, prefilterDescriptor);
                shCoefficientsHandle = m_History.GetBuffer(InfinityShaderIDs.AtmosphereSkySH, shDescriptor);
                return;
            }

            cubemapHandle = m_History.GetWriteTexture(InfinityShaderIDs.AtmosphereCubemap, cubemapDescriptor);
            prefilterHandle = m_History.GetWriteTexture(InfinityShaderIDs.AtmosphereGGXPrefilter, prefilterDescriptor);
            shCoefficientsHandle = m_History.GetWriteBuffer(InfinityShaderIDs.AtmosphereSkySH, shDescriptor);
            if (!pendingHit)
            {
                m_PendingIBLKey = key;
            }
        }

        // The sky radiance SH (E / pi band factors applied) a frame-scope reader may use: the last committed result of the
        // requested source, never this frame's pending one, so that reader lags the cameras by one frame. False until the
        // source has committed once.
        public bool TryGetCommittedSkySH(bool customSky, out BufferHandle handle)
        {
            handle = default;
            bool committed = customSky ? m_HasCustomSkyIBL : m_HasIBL;
            return committed && m_History.TryGetCommittedBuffer(customSky ? InfinityShaderIDs.CustomSkySH : InfinityShaderIDs.AtmosphereSkySH, out handle);
        }

        public void MarkIBLProduced()
        {
            m_History.MarkProduced(InfinityShaderIDs.AtmosphereCubemap);
            m_History.MarkProduced(InfinityShaderIDs.AtmosphereGGXPrefilter);
            m_History.MarkProduced(InfinityShaderIDs.AtmosphereSkySH);
            m_IBLProducedThisFrame = true;
        }

        public void ResolvePreviewIBL(
            in PreviewIBLKey key,
            in TextureDescriptor cubemapDescriptor,
            in TextureDescriptor prefilterDescriptor,
            in BufferDescriptor shDescriptor,
            out TextureHandle cubemapHandle,
            out TextureHandle prefilterHandle,
            out BufferHandle shCoefficientsHandle,
            out bool hit)
        {
            bool committedHit = m_HasPreviewIBL && m_PreviewIBLKey.Equals(key);
            bool pendingHit = m_PreviewIBLProducedThisFrame && m_PendingPreviewIBLKey.Equals(key);
            if (m_PreviewIBLProducedThisFrame && !pendingHit)
            {
                m_History.DiscardPending(InfinityShaderIDs.PreviewEnvironmentCubemap);
                m_History.DiscardPending(InfinityShaderIDs.PreviewGGXPrefilter);
                m_History.DiscardPending(InfinityShaderIDs.PreviewSkySH);
                m_PreviewIBLProducedThisFrame = false;
            }
            hit = committedHit || pendingHit;

            if (committedHit && !pendingHit)
            {
                cubemapHandle = m_History.GetTexture(InfinityShaderIDs.PreviewEnvironmentCubemap, cubemapDescriptor);
                prefilterHandle = m_History.GetTexture(InfinityShaderIDs.PreviewGGXPrefilter, prefilterDescriptor);
                shCoefficientsHandle = m_History.GetBuffer(InfinityShaderIDs.PreviewSkySH, shDescriptor);
                return;
            }

            cubemapHandle = m_History.GetWriteTexture(InfinityShaderIDs.PreviewEnvironmentCubemap, cubemapDescriptor);
            prefilterHandle = m_History.GetWriteTexture(InfinityShaderIDs.PreviewGGXPrefilter, prefilterDescriptor);
            shCoefficientsHandle = m_History.GetWriteBuffer(InfinityShaderIDs.PreviewSkySH, shDescriptor);
            if (!pendingHit)
            {
                m_PendingPreviewIBLKey = key;
            }
        }

        public void MarkPreviewIBLProduced()
        {
            m_History.MarkProduced(InfinityShaderIDs.PreviewEnvironmentCubemap);
            m_History.MarkProduced(InfinityShaderIDs.PreviewGGXPrefilter);
            m_History.MarkProduced(InfinityShaderIDs.PreviewSkySH);
            m_PreviewIBLProducedThisFrame = true;
        }

        public void ResolveCustomSkyIBL(
            in CustomSkyIBLKey key,
            in TextureDescriptor cubemapDescriptor,
            in TextureDescriptor prefilterDescriptor,
            in BufferDescriptor shDescriptor,
            out TextureHandle cubemapHandle,
            out TextureHandle prefilterHandle,
            out BufferHandle shCoefficientsHandle,
            out bool hit)
        {
            bool committedHit = m_HasCustomSkyIBL && m_CustomSkyIBLKey.Equals(key);
            bool pendingHit = m_CustomSkyIBLProducedThisFrame && m_PendingCustomSkyIBLKey.Equals(key);
            if (m_CustomSkyIBLProducedThisFrame && !pendingHit)
            {
                m_History.DiscardPending(InfinityShaderIDs.CustomSkyCubemap);
                m_History.DiscardPending(InfinityShaderIDs.CustomSkyGGXPrefilter);
                m_History.DiscardPending(InfinityShaderIDs.CustomSkySH);
                m_CustomSkyIBLProducedThisFrame = false;
            }
            hit = committedHit || pendingHit;

            if (committedHit && !pendingHit)
            {
                cubemapHandle = m_History.GetTexture(InfinityShaderIDs.CustomSkyCubemap, cubemapDescriptor);
                prefilterHandle = m_History.GetTexture(InfinityShaderIDs.CustomSkyGGXPrefilter, prefilterDescriptor);
                shCoefficientsHandle = m_History.GetBuffer(InfinityShaderIDs.CustomSkySH, shDescriptor);
                return;
            }

            cubemapHandle = m_History.GetWriteTexture(InfinityShaderIDs.CustomSkyCubemap, cubemapDescriptor);
            prefilterHandle = m_History.GetWriteTexture(InfinityShaderIDs.CustomSkyGGXPrefilter, prefilterDescriptor);
            shCoefficientsHandle = m_History.GetWriteBuffer(InfinityShaderIDs.CustomSkySH, shDescriptor);
            if (!pendingHit)
            {
                m_PendingCustomSkyIBLKey = key;
            }
        }

        public void MarkCustomSkyIBLProduced()
        {
            m_History.MarkProduced(InfinityShaderIDs.CustomSkyCubemap);
            m_History.MarkProduced(InfinityShaderIDs.CustomSkyGGXPrefilter);
            m_History.MarkProduced(InfinityShaderIDs.CustomSkySH);
            m_CustomSkyIBLProducedThisFrame = true;
        }

        public void CommitFrame()
        {
            m_History.CommitFrame();
            if (m_SharedProducedThisFrame)
            {
                m_SharedKey = m_PendingSharedKey;
                m_HasShared = true;
            }

            if (m_IBLProducedThisFrame)
            {
                m_IBLKey = m_PendingIBLKey;
                m_HasIBL = true;
            }

            if (m_PreviewIBLProducedThisFrame)
            {
                m_PreviewIBLKey = m_PendingPreviewIBLKey;
                m_HasPreviewIBL = true;
            }

            if (m_CustomSkyIBLProducedThisFrame)
            {
                m_CustomSkyIBLKey = m_PendingCustomSkyIBLKey;
                m_HasCustomSkyIBL = true;
            }

            m_SharedProducedThisFrame = false;
            m_IBLProducedThisFrame = false;
            m_PreviewIBLProducedThisFrame = false;
            m_CustomSkyIBLProducedThisFrame = false;
        }

        // Writes land in pending ping-pong targets, never in committed ones, so dropping what no queued pass produced
        // is safe even when the queue is uncertain; the other cameras' production stays pending.
        public void GraphFailed(bool queueUncertain) => m_History.DiscardUnproducedPending();

        // The committed atmosphere cubemap (6-slice Texture2DArray, CubemapFaceDirection layout), if one was produced.
        public bool TryGetCubemap(out RenderTexture cubemap)
        {
            cubemap = null;
            if (!m_HasIBL || !m_History.TryGetCommittedTexture(InfinityShaderIDs.AtmosphereCubemap, out RTHandle handle))
            {
                return false;
            }
            cubemap = handle.rt;
            return true;
        }

        public void RollbackPending()
        {
            m_History.RollbackPending();
            m_SharedProducedThisFrame = false;
            m_IBLProducedThisFrame = false;
            m_PreviewIBLProducedThisFrame = false;
            m_CustomSkyIBLProducedThisFrame = false;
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

    internal sealed class AtmosphereViewCache : IFrameTransaction, IDisposable
    {
        private readonly HistoryCache m_History;
        private AtmosphereViewKey m_Key;
        private AtmosphereViewKey m_PendingKey;
        private bool m_HasKey;
        private bool m_ProducedThisFrame;

        public AtmosphereViewCache(ResourcePool pool)
        {
            m_History = new HistoryCache(pool);
        }

        public int RetiredQueuedCount => m_History.RetiredQueuedCount;

        public void BeginFrame()
        {
            m_History.BeginFrame();
            m_ProducedThisFrame = false;
        }

        public void Resolve(
            in AtmosphereViewKey key,
            in TextureDescriptor skyViewDescriptor,
            in TextureDescriptor aerialDescriptor,
            in TextureDescriptor aerialTransmittanceDescriptor,
            in BufferDescriptor sunDescriptor,
            out TextureHandle skyViewHandle,
            out TextureHandle aerialHandle,
            out TextureHandle aerialTransmittanceHandle,
            out BufferHandle sunBufferHandle,
            out bool hit)
        {
            bool committedHit = m_HasKey && m_Key.Equals(key);
            bool pendingHit = m_ProducedThisFrame && m_PendingKey.Equals(key);
            hit = committedHit || pendingHit;

            if (committedHit && !pendingHit)
            {
                skyViewHandle = m_History.GetTexture(InfinityShaderIDs.AtmosphereSkyViewLUT, skyViewDescriptor);
                aerialHandle = m_History.GetTexture(InfinityShaderIDs.AtmosphereAerialPerspectiveLUT, aerialDescriptor);
                aerialTransmittanceHandle = m_History.GetTexture(InfinityShaderIDs.AtmosphereAerialTransmittance, aerialTransmittanceDescriptor);
                sunBufferHandle = m_History.GetBuffer(InfinityShaderIDs.AtmosphereSunBuffer, sunDescriptor);
                return;
            }

            skyViewHandle = m_History.GetWriteTexture(InfinityShaderIDs.AtmosphereSkyViewLUT, skyViewDescriptor);
            aerialHandle = m_History.GetWriteTexture(InfinityShaderIDs.AtmosphereAerialPerspectiveLUT, aerialDescriptor);
            aerialTransmittanceHandle = m_History.GetWriteTexture(InfinityShaderIDs.AtmosphereAerialTransmittance, aerialTransmittanceDescriptor);
            sunBufferHandle = m_History.GetWriteBuffer(InfinityShaderIDs.AtmosphereSunBuffer, sunDescriptor);
            if (!pendingHit)
            {
                m_PendingKey = key;
            }
        }

        public void MarkProduced()
        {
            m_History.MarkProduced(InfinityShaderIDs.AtmosphereSkyViewLUT);
            m_History.MarkProduced(InfinityShaderIDs.AtmosphereAerialPerspectiveLUT);
            m_History.MarkProduced(InfinityShaderIDs.AtmosphereAerialTransmittance);
            m_History.MarkProduced(InfinityShaderIDs.AtmosphereSunBuffer);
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
        public void GraphFailed(bool queueUncertain) => RollbackPending();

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
