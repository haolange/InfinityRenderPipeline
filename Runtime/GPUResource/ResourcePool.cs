using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace InfinityTech.Rendering.GPUResource
{
    public class ResourcePool
    {
        public BufferCache buffers
        {
            get;
        }
        public TextureCache textures
        {
            get;
        }
        private readonly Dictionary<GraphicsBuffer, ResourceUsage> m_BufferUses = new Dictionary<GraphicsBuffer, ResourceUsage>();
        private readonly Dictionary<RTHandle, ResourceUsage> m_TextureUses = new Dictionary<RTHandle, ResourceUsage>();
        private readonly Dictionary<RenderTexture, ResourceUsage> m_TexturePhysicalUses = new Dictionary<RenderTexture, ResourceUsage>();
        private readonly HashSet<ResourceUsage> m_PendingUses = new HashSet<ResourceUsage>();
        private readonly HashSet<int> m_SubmittedAwaitingJoin = new HashSet<int>();
        private int m_RecordingEpoch;
        private bool m_RecordingOpen, m_DisposeRequested, m_DisposalPolling, m_NeedsQueueDrain;
        private readonly List<ResourceUsage> m_CompletedUses = new List<ResourceUsage>();

        internal int recordingEpoch => m_RecordingEpoch;
        internal bool requiresQueueDrain => m_NeedsQueueDrain;
        internal void QueueDrainAccepted() => m_NeedsQueueDrain = false;
        internal void BeginFrame()
        {
            if (m_RecordingOpen)
            {
                SubmissionUncertain(true);
            }
            unchecked
            {
                m_RecordingEpoch++;
            }
            m_RecordingOpen = true;
        }
        internal void EnsureRecording()
        {
            if (!m_RecordingOpen)
            {
                BeginFrame();
            }
        }
        internal void QueueAttempt(ResourceUsage usage, bool asyncCompute, ResourceReuseFence fence)
        {
            if (usage == null)
            {
                return;
            }
            EnsureRecording();
            usage.QueueAttempt(m_RecordingEpoch, asyncCompute, fence);
            m_PendingUses.Add(usage);
        }
        internal void SubmissionUncertain(bool closeRecording = false)
        {
            foreach (var usage in m_PendingUses)
            {
                usage.MarkUncertain();
            }
            m_NeedsQueueDrain |= m_PendingUses.Count != 0;
            if (closeRecording)
            {
                m_RecordingOpen = false;
            }
        }
        internal void SubmissionNeedsJoin()
        {
            m_SubmittedAwaitingJoin.Add(m_RecordingEpoch);
            SubmissionUncertain(true);
        }
        internal void AfterSubmit(GraphicsFence completion, ResourceReuseFence joinedTail)
        {
            AcknowledgeSubmission(m_RecordingEpoch, completion, joinedTail);
            if (!m_NeedsQueueDrain)
            {
                foreach (int epoch in m_SubmittedAwaitingJoin)
                {
                    AcknowledgeSubmission(epoch, completion, joinedTail);
                }
                m_SubmittedAwaitingJoin.Clear();
            }
            m_RecordingOpen = false;
            textures.AfterSubmit(400L * 1024 * 1024, completion);
            buffers.AfterSubmit(64L * 1024 * 1024, completion);
        }
        internal void AcknowledgeSubmission(int epoch, GraphicsFence completion, ResourceReuseFence joinedTail)
        {
            m_CompletedUses.Clear();
            foreach (var usage in m_PendingUses)
            {
                usage.Submitted(epoch, completion, joinedTail);
                if (!usage.pending)
                {
                    m_CompletedUses.Add(usage);
                }
            }
            foreach (var usage in m_CompletedUses)
            {
                m_PendingUses.Remove(usage);
            }
            m_CompletedUses.Clear();
        }
        internal ResourceUsage BufferUsage(GraphicsBuffer buffer) => buffer != null && m_BufferUses.TryGetValue(buffer, out var usage) ? usage : null;
        internal ResourceUsage TextureUsage(RTHandle texture)
        {
            if (texture == null)
            {
                return null;
            }
            if (m_TextureUses.TryGetValue(texture, out var usage))
            {
                return usage;
            }
            return texture.rt != null && m_TexturePhysicalUses.TryGetValue(texture.rt, out usage) ? usage : null;
        }
        internal bool CanWriteBuffer(in BufferHandle bufferHandle)
        {
            var usage = BufferUsage(bufferHandle.buffer) ?? throw new InvalidOperationException("CPU writes require a buffer owned by this pool.");
            return !usage.returned && usage.CanWriteCpu;
        }

        public ResourcePool()
        {
            buffers = new BufferCache();
            textures = new TextureCache();
            buffers.resourceDestroyed = resource => m_BufferUses.Remove(resource);
            textures.resourceDestroyed = resource =>
            {
                if (m_TextureUses.TryGetValue(resource, out var usage))
                {
                    m_TexturePhysicalUses.Remove(usage.textureIdentity);
                }
                m_TextureUses.Remove(resource);
            };
        }

        public BufferHandle GetBuffer(in BufferDescriptor descriptor)
            => GetBuffer(descriptor, false, false, out _);

        internal BufferHandle GetBuffer(in BufferDescriptor descriptor, bool commandUse, bool asyncCompute, out ResourceReuseFence reuseFence)
        {
            if (m_DisposeRequested)
            {
                throw new ObjectDisposedException(nameof(ResourcePool));
            }
            if (commandUse)
            {
                EnsureRecording();
            }
            GraphicsBuffer buffer;

            if (!buffers.Pull(descriptor.GetHashCode(), descriptor, commandUse, asyncCompute, m_RecordingEpoch, out buffer, out reuseFence))
            {
                buffer = new GraphicsBuffer(descriptor.target, descriptor.count, descriptor.stride);
                buffer.name = descriptor.name;
                buffers.RecordAllocation(descriptor);
                m_BufferUses.Add(buffer, new ResourceUsage());
            }
            ResourceUsage acquired = m_BufferUses[buffer];
            acquired.returned = false;
            return new BufferHandle(++acquired.lease, descriptor, buffer);
        }

        public void ReleaseBuffer(in BufferHandle bufferHandle) => ReleaseBuffer(bufferHandle, default);

        internal void ReleaseBuffer(in BufferHandle bufferHandle, ResourceReuseFence reuseFence)
        {
            var usage = BufferUsage(bufferHandle.buffer) ?? throw new InvalidOperationException("Cannot return a buffer owned by another pool.");
            if (usage.returned || usage.lease != bufferHandle.lease)
            {
                throw new InvalidOperationException(usage.returned ? "Buffer returned twice." : "Buffer returned through a handle of an earlier acquisition.");
            }
            usage.SetTail(reuseFence);
            usage.returned = true;
            buffers.Push(bufferHandle.descriptor.GetHashCode(), bufferHandle.descriptor, bufferHandle.buffer, usage);
        }

        public TextureHandle GetTexture(in TextureDescriptor descriptor)
            => GetTexture(descriptor, false, false, out _);

        internal TextureHandle GetTexture(in TextureDescriptor descriptor, bool commandUse, bool asyncCompute, out ResourceReuseFence reuseFence)
        {
            if (m_DisposeRequested)
            {
                throw new ObjectDisposedException(nameof(ResourcePool));
            }
            if (commandUse)
            {
                EnsureRecording();
            }
            RTHandle texture;
            var physical = descriptor.PhysicalDescriptor();

            if (!textures.Pull(physical.GetHashCode(), physical, commandUse, asyncCompute, m_RecordingEpoch, out texture, out reuseFence))
            {
                var allocInfo = new RTHandleAllocInfo(descriptor.name)
                {
                    slices = descriptor.slices,
                    format = descriptor.depthStencilFormat != UnityEngine.Experimental.Rendering.GraphicsFormat.None ? descriptor.depthStencilFormat : descriptor.colorFormat,
                    filterMode = descriptor.filterMode,
                    wrapModeU = descriptor.wrapMode,
                    wrapModeV = descriptor.wrapMode,
                    wrapModeW = descriptor.wrapMode,
                    dimension = descriptor.dimension,
                    enableRandomWrite = descriptor.enableRandomWrite,
                    useMipMap = descriptor.useMipMap,
                    autoGenerateMips = descriptor.autoGenerateMips,
                    isShadowMap = descriptor.isShadowMap,
                    anisoLevel = descriptor.anisoLevel,
                    mipMapBias = descriptor.mipMapBias,
                    msaaSamples = (MSAASamples)descriptor.msaaSamples,
                    bindTextureMS = descriptor.bindTextureMS,
                    memoryless = descriptor.memoryless,
                };
                texture = RTHandles.Alloc(descriptor.physicalWidth, descriptor.physicalHeight, allocInfo);
                textures.RecordAllocation(physical);
                var usage = new ResourceUsage { textureIdentity = texture.rt };
                m_TextureUses.Add(texture, usage);
                m_TexturePhysicalUses.Add(texture.rt, usage);
            }
            ResourceUsage acquired = m_TextureUses[texture];
            acquired.returned = false;
            return new TextureHandle(++acquired.lease, descriptor, texture);
        }

        public void ReleaseTexture(in TextureHandle textureHandle) => ReleaseTexture(textureHandle, default);

        internal void ReleaseTexture(in TextureHandle textureHandle, ResourceReuseFence reuseFence)
        {
            var usage = TextureUsage(textureHandle.texture) ?? throw new InvalidOperationException("Cannot return a texture owned by another pool.");
            if (usage.returned || usage.lease != textureHandle.lease)
            {
                throw new InvalidOperationException(usage.returned ? "Texture returned twice." : "Texture returned through a handle of an earlier acquisition.");
            }
            usage.SetTail(reuseFence);
            usage.returned = true;
            var physical = textureHandle.descriptor.PhysicalDescriptor();
            textures.Push(physical.GetHashCode(), physical, textureHandle.texture, usage);
        }

        public void Dispose()
        {
            m_DisposeRequested = true;
            PollDisposal();
            if (m_BufferUses.Count == 0 && m_TextureUses.Count == 0 || m_DisposalPolling)
            {
                return;
            }
            // Keep the physical owner alive until its recorded/submitted uses really finish.
            // Polling never treats an update, next frame or a GPU wait as completion.
            m_DisposalPolling = true;
#if UNITY_EDITOR
            UnityEditor.EditorApplication.update += PollDisposal;
#else
            Application.onBeforeRender += PollDisposal;
#endif
        }
        private void PollDisposal()
        {
            buffers.DisposeCompleted();
            textures.DisposeCompleted();
            if (m_BufferUses.Count != 0 || m_TextureUses.Count != 0 || !m_DisposalPolling)
            {
                return;
            }
#if UNITY_EDITOR
            UnityEditor.EditorApplication.update -= PollDisposal;
#else
            Application.onBeforeRender -= PollDisposal;
#endif
            m_DisposalPolling = false;
        }
    }
}
