using System;
using UnityEngine;
using UnityEngine.Rendering;
using System.Collections.Generic;
using UnityEngine.Experimental.Rendering;

namespace InfinityTech.Rendering.GPUResource
{
    public enum EMSAASamples
    {
        None = 1,
        MSAA2x = 2,
        MSAA4x = 4,
        MSAA8x = 8
    }

    public struct BufferDescriptor : IEquatable<BufferDescriptor>
    {
        // Format estimate of the allocation size, the one estimate the pool and the graph report.
        public long EstimateBytes() => (long)count * stride;

        public string name;

        public int count;
        public int stride;
        public GraphicsBuffer.Target target;

        public BufferDescriptor(int count, int stride, GraphicsBuffer.Target target = GraphicsBuffer.Target.Structured) : this()
        {
            this.target = target;
            this.count = count;
            this.stride = stride;
        }

        public bool Equals(BufferDescriptor other)
        {
            return count == other.count
                && stride == other.stride
                && target == other.target;
        }

        public override bool Equals(object obj)
        {
            return obj is BufferDescriptor other && Equals(other);
        }

        public override int GetHashCode()
        {
            int hashCode = 17;
            hashCode = hashCode * 23 + count;
            hashCode = hashCode * 23 + stride;
            hashCode = hashCode * 23 + (int)target;
            return hashCode;
        }
    }

    [Serializable]
    public struct TextureDescriptor : IEquatable<TextureDescriptor>
    {
        // Format estimate of the physical allocation including mips, slices and MSAA samples; not driver residency.
        public long EstimateBytes()
        {
            long bytes = 0;
            int width = physicalWidth, height = physicalHeight;
            do
            {
                long texelBytes = 0;
                if (colorFormat != GraphicsFormat.None)
                {
                    texelBytes += GraphicsFormatUtility.ComputeMipmapSize(width, height, colorFormat);
                }
                if (depthStencilFormat != GraphicsFormat.None)
                {
                    texelBytes += GraphicsFormatUtility.ComputeMipmapSize(width, height, depthStencilFormat);
                }
                if (colorFormat == GraphicsFormat.None && depthStencilFormat == GraphicsFormat.None)
                {
                    texelBytes += GraphicsFormatUtility.ComputeMipmapSize(width, height, GraphicsFormat.D32_SFloat);
                }
                bytes += texelBytes * Math.Max(1, slices) * Math.Max(1, (int)msaaSamples);
                if (!useMipMap || (width == 1 && height == 1))
                {
                    break;
                }
                width = Math.Max(1, width / 2);
                height = Math.Max(1, height / 2);
            } while (true);
            return bytes;
        }

        public string name;

        public int width;
        public int height;
        public int allocationWidth, allocationHeight;
        public ETextureSizingDomain sizingDomain;
        public int viewDivisor;
        public int physicalWidth => allocationWidth > 0 ? allocationWidth : width;
        public int physicalHeight => allocationHeight > 0 ? allocationHeight : height;
        public TextureView view => new TextureView(new Unity.Mathematics.int2(width, height), new Unity.Mathematics.int2(physicalWidth, physicalHeight));
        public TextureDescriptor PhysicalDescriptor()
        {
            var physical = this;
            physical.width = physicalWidth;
            physical.height = physicalHeight;
            physical.allocationWidth = physical.allocationHeight = 0;
            physical.sizingDomain = ETextureSizingDomain.Exact;
            physical.viewDivisor = 0;
            return physical;
        }
        public int slices;
        public GraphicsFormat depthStencilFormat;
        public GraphicsFormat colorFormat;
        public FilterMode filterMode;
        public TextureWrapMode wrapMode;
        public TextureDimension dimension;
        public bool enableRandomWrite;
        public bool useMipMap;
        public bool autoGenerateMips;
        public bool isShadowMap;
        public int anisoLevel;
        public float mipMapBias;
        public bool bindTextureMS;
        public EMSAASamples msaaSamples;
        // Pool identity includes this so a memoryless allocation is never reused as an ordinary texture.
        public RenderTextureMemoryless memoryless;
        public Color clearColor;

        // The shape every compute and sampling target starts from: 2D, clamp addressing, bilinear filtering, random write,
        // no depth or MSAA. A feature changes only what differs (mips, filter, dimension, write access).
        public static TextureDescriptor Create2D(string name, int width, int height, GraphicsFormat format, ETextureSizingDomain domain, int divisor = 1)
        {
            return new TextureDescriptor(width, height, domain, divisor)
            {
                name = name, dimension = TextureDimension.Tex2D, colorFormat = format, enableRandomWrite = true,
                filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp
            };
        }

        public static TextureDescriptor CreateDepthStencil(string name, int width, int height, GraphicsFormat depthStencilFormat, ETextureSizingDomain domain, int divisor = 1)
        {
            return new TextureDescriptor(width, height, domain, divisor)
            {
                name = name, dimension = TextureDimension.Tex2D, colorFormat = GraphicsFormat.None,
                depthStencilFormat = depthStencilFormat, filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp
            };
        }

        public TextureDescriptor(int width, int height, ETextureSizingDomain domain, int divisor = 1) : this(width, height)
        { sizingDomain = domain; viewDivisor = divisor; }

        public TextureDescriptor(int Width, int Height) : this()
        {
            width = Width;
            height = Height;
            slices = 1;

            clearColor = Color.black;
            bindTextureMS = false;
            isShadowMap = false;
            enableRandomWrite = false;

            msaaSamples = EMSAASamples.None;
            depthStencilFormat = GraphicsFormat.None;
            wrapMode = TextureWrapMode.Repeat;
        }

        public TextureDescriptor(int Width, int Height, int SliceOrDepth) : this()
        {
            width = Width;
            height = Height;
            slices = SliceOrDepth;

            clearColor = Color.black;
            bindTextureMS = false;
            isShadowMap = false;
            enableRandomWrite = false;

            msaaSamples = EMSAASamples.None;
            depthStencilFormat = GraphicsFormat.None;
            wrapMode = TextureWrapMode.Repeat;
        }

        public bool Equals(TextureDescriptor target)
        {
            return allocationWidth == target.allocationWidth && allocationHeight == target.allocationHeight
                && sizingDomain == target.sizingDomain && viewDivisor == target.viewDivisor
                && width == target.width
                && height == target.height
                && slices == target.slices
                && mipMapBias.Equals(target.mipMapBias)
                && depthStencilFormat == target.depthStencilFormat
                && colorFormat == target.colorFormat
                && filterMode == target.filterMode
                && wrapMode == target.wrapMode
                && dimension == target.dimension
                && anisoLevel == target.anisoLevel
                && enableRandomWrite == target.enableRandomWrite
                && useMipMap == target.useMipMap
                && autoGenerateMips == target.autoGenerateMips
                && isShadowMap == target.isShadowMap
                && msaaSamples == target.msaaSamples
                && bindTextureMS == target.bindTextureMS
                && memoryless == target.memoryless;
        }

        public override bool Equals(object target)
        {
            return target is TextureDescriptor other && Equals(other);
        }

        public override int GetHashCode()
        {
            int hashCode = 17;
            hashCode = hashCode * 23 + allocationWidth;
            hashCode = hashCode * 23 + allocationHeight;
            hashCode = hashCode * 23 + (int)sizingDomain;
            hashCode = hashCode * 23 + viewDivisor;
            hashCode = hashCode * 23 + width;
            hashCode = hashCode * 23 + height;
            hashCode = hashCode * 23 + slices;
            hashCode = hashCode * 23 + mipMapBias.GetHashCode();
            hashCode = hashCode * 23 + (int)depthStencilFormat;
            hashCode = hashCode * 23 + (int)colorFormat;
            hashCode = hashCode * 23 + (int)filterMode;
            hashCode = hashCode * 23 + (int)wrapMode;
            hashCode = hashCode * 23 + (int)dimension;
            hashCode = hashCode * 23 + anisoLevel;
            hashCode = hashCode * 23 + (enableRandomWrite ? 1 : 0);
            hashCode = hashCode * 23 + (useMipMap ? 1 : 0);
            hashCode = hashCode * 23 + (autoGenerateMips ? 1 : 0);
            hashCode = hashCode * 23 + (isShadowMap ? 1 : 0);
            hashCode = hashCode * 23 + (int)msaaSamples;
            hashCode = hashCode * 23 + (bindTextureMS ? 1 : 0);
            hashCode = hashCode * 23 + (int)memoryless;
            return hashCode;
        }
    }

    // One acquisition of a pooled buffer. lease is the acquisition generation; returning a handle from an older
    // acquisition of the same buffer is rejected.
    public readonly struct BufferHandle
    {
        internal readonly int lease;
        internal readonly BufferDescriptor descriptor;
        public readonly GraphicsBuffer buffer;

        internal BufferHandle(int lease, in BufferDescriptor descriptor, GraphicsBuffer buffer)
        {
            this.lease = lease;
            this.descriptor = descriptor;
            this.buffer = buffer;
        }

        public static implicit operator GraphicsBuffer(in BufferHandle bufferHandle) => bufferHandle.buffer;
    }

    // One acquisition of a pooled texture; lease works as for BufferHandle.
    public readonly struct TextureHandle
    {
        internal readonly int lease;
        internal readonly TextureDescriptor descriptor;
        public readonly RTHandle texture;

        internal TextureHandle(int lease, in TextureDescriptor descriptor, RTHandle texture)
        {
            this.lease = lease;
            this.descriptor = descriptor;
            this.texture = texture;
        }

        public static implicit operator RTHandle(in TextureHandle textureHandle) => textureHandle.texture;
    }

    // A pooled allocation may still have readers on both queues. A new command user
    // waits only for the opposite queue; CPU users may acquire it after both complete.
    internal struct ResourceReuseFence
    {
        internal bool hasGraphics, hasCompute;
        internal GraphicsFence graphics, compute, graphicsCompletion, computeCompletion;
        internal bool passed => (!hasGraphics || graphicsCompletion.passed) && (!hasCompute || computeCompletion.passed);
        internal void Wait(CommandBuffer commands, bool asyncCompute)
        {
            if (asyncCompute && hasGraphics)
            {
                commands.WaitOnAsyncGraphicsFence(graphics);
            }
            if (!asyncCompute && hasCompute)
            {
                commands.WaitOnAsyncGraphicsFence(compute);
            }
        }
    }

    public abstract class GPUResourceCache<TResource, TDescriptor>
        where TResource : class
        where TDescriptor : struct, IEquatable<TDescriptor>
    {
        protected struct Entry
        {
            public TDescriptor descriptor;
            public TResource resource;
            public long lastUse, bytes;
            internal ResourceUsage usage;
        }
        private struct RetiredEntry
        {
            public Entry entry;
            public GraphicsFence fence;
        }
        protected readonly Dictionary<int, List<Entry>> m_ResourcePool = new Dictionary<int, List<Entry>>(64);
        private readonly List<RetiredEntry> m_Retired = new List<RetiredEntry>();
        private long m_Epoch;
        internal Action<TResource> resourceDestroyed;
        public long estimatedIdleBytes
        {
            get;
            private set;
        }
        public long estimatedRetiredBytes
        {
            get;
            private set;
        }
        public long allocationCount
        {
            get;
            private set;
        }
        public long reuseCount
        {
            get;
            private set;
        }
        public long evictionCount
        {
            get;
            private set;
        }
        private readonly Stack<List<Entry>> m_EmptyBuckets = new Stack<List<Entry>>();
        public long estimatedAllocatedBytes
        {
            get;
            private set;
        }
        public long estimatedPeakBytes
        {
            get;
            private set;
        }
        public long estimatedActiveBytes => estimatedAllocatedBytes - estimatedIdleBytes - estimatedRetiredBytes;
        protected abstract void ReleaseInternalResource(TResource resource);
        protected abstract long EstimateBytes(in TDescriptor descriptor);
        public void RecordAllocation(in TDescriptor descriptor)
        {
            allocationCount++;
            estimatedAllocatedBytes += EstimateBytes(descriptor);
            estimatedPeakBytes = Math.Max(estimatedPeakBytes, estimatedAllocatedBytes);
        }
        internal bool Pull(in int hashCode, in TDescriptor descriptor, bool commandUse, bool asyncCompute, int recordingEpoch,
            out TResource resource, out ResourceReuseFence reuseFence)
        {
            if (m_ResourcePool.TryGetValue(hashCode, out var list))
                for (int i = list.Count - 1; i >= 0; --i)
                {
                    Entry entry = list[i];
                    if (!entry.descriptor.Equals(descriptor))
                    {
                        continue;
                    }
                    reuseFence = default;
                    if (commandUse)
                    {
                        if (!entry.usage.CanAcquireCommands(asyncCompute, recordingEpoch, out reuseFence))
                        {
                            continue;
                        }
                    }
                    else if (!entry.usage.CanWriteCpu)
                    {
                        continue;
                    }
                    resource = entry.resource;
                    list.RemoveAt(i);
                    if (list.Count == 0)
                    {
                        m_ResourcePool.Remove(hashCode);
                        m_EmptyBuckets.Push(list);
                    }
                    estimatedIdleBytes -= entry.bytes;
                    reuseCount++;
                    return true;
                }
            resource = null;
            reuseFence = default;
            return false;
        }
        internal void Push(in int hash, in TDescriptor descriptor, TResource resource, ResourceUsage usage)
        {
            if (!m_ResourcePool.TryGetValue(hash, out var list))
            {
                m_ResourcePool.Add(hash, list = m_EmptyBuckets.Count > 0 ? m_EmptyBuckets.Pop() : new List<Entry>());
            }
            long bytes = EstimateBytes(descriptor);
            list.Add(new Entry { descriptor = descriptor, resource = resource, bytes = bytes, lastUse = m_Epoch, usage = usage });
            estimatedIdleBytes += bytes;
        }
        public void AfterSubmit(long watermark, GraphicsFence fence)
        {
            m_Epoch++;
            for (int i = m_Retired.Count - 1; i >= 0; --i)
            {
                if (!m_Retired[i].fence.passed)
                {
                    continue;
                }
                Entry entry = m_Retired[i].entry;
                // A retirement fence is not authority to discard recording references
                // or another unresolved submission tracked by the physical owner.
                if (!entry.usage.CanWriteCpu)
                {
                    continue;
                }
                Destroy(entry.resource);
                estimatedRetiredBytes -= entry.bytes;
                estimatedAllocatedBytes -= entry.bytes;
                m_Retired.RemoveAt(i);
            }
            // The retention budget covers returned entries. Live leases cannot be evicted and
            // must not force the pool to discard every reusable buffer between camera submissions.
            while (estimatedIdleBytes > watermark)
            {
                int bucket = 0, index = -1;
                long oldest = long.MaxValue;
                foreach (var pair in m_ResourcePool)
                    for (int i = 0; i < pair.Value.Count; ++i)
                    {
                        Entry candidate = pair.Value[i];
                        if (m_Epoch - candidate.lastUse <= 2 || candidate.lastUse >= oldest)
                        {
                            continue;
                        }
                        if (!candidate.usage.CanAcquireCommands(false, int.MinValue, out _))
                        {
                            continue;
                        }
                        bucket = pair.Key;
                        index = i;
                        oldest = candidate.lastUse;
                    }
                if (index < 0)
                {
                    break;
                }
                var entries = m_ResourcePool[bucket];
                Entry entry = entries[index];
                entries.RemoveAt(index);
                if (entries.Count == 0)
                {
                    m_ResourcePool.Remove(bucket);
                    m_EmptyBuckets.Push(entries);
                }
                estimatedIdleBytes -= entry.bytes;
                estimatedRetiredBytes += entry.bytes;
                evictionCount++;
                m_Retired.Add(new RetiredEntry { entry = entry, fence = fence });
            }
        }
        private void Destroy(TResource resource)
        {
            ReleaseInternalResource(resource);
            resourceDestroyed?.Invoke(resource);
        }
        internal bool DisposeCompleted()
        {
            var empty = new List<int>();
            foreach (var pair in m_ResourcePool)
            {
                var entries = pair.Value;
                for (int i = entries.Count - 1; i >= 0; --i)
                {
                    Entry entry = entries[i];
                    if (!entry.usage.CanWriteCpu)
                    {
                        continue;
                    }
                    Destroy(entry.resource);
                    entries.RemoveAt(i);
                    estimatedAllocatedBytes -= entry.bytes;
                    estimatedIdleBytes -= entry.bytes;
                }
                if (entries.Count == 0)
                {
                    empty.Add(pair.Key);
                }
            }
            foreach (int key in empty)
            {
                m_ResourcePool.Remove(key);
            }
            for (int i = m_Retired.Count - 1; i >= 0; --i)
            {
                var retired = m_Retired[i];
                if (!retired.fence.passed || !retired.entry.usage.CanWriteCpu)
                {
                    continue;
                }
                Destroy(retired.entry.resource);
                m_Retired.RemoveAt(i);
                estimatedAllocatedBytes -= retired.entry.bytes;
                estimatedRetiredBytes -= retired.entry.bytes;
            }
            return m_ResourcePool.Count == 0 && m_Retired.Count == 0;
        }
        public void Dispose()
        {
            if (!DisposeCompleted())
                throw new InvalidOperationException("Resource cache destruction requires completed GPU uses and no recording references. Dispose its owning ResourcePool to defer destruction.");
        }
    }
    public sealed class BufferCache : GPUResourceCache<GraphicsBuffer, BufferDescriptor>
    {
        protected override void ReleaseInternalResource(GraphicsBuffer resource) => resource.Release();
        protected override long EstimateBytes(in BufferDescriptor descriptor) => descriptor.EstimateBytes();
    }
    public sealed class TextureCache : GPUResourceCache<RTHandle, TextureDescriptor>
    {
        protected override void ReleaseInternalResource(RTHandle resource) => resource.Release();
        protected override long EstimateBytes(in TextureDescriptor descriptor) => descriptor.EstimateBytes();
    }
}
