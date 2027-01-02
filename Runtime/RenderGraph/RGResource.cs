using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Experimental.Rendering;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using InfinityTech.Rendering.GPUResource;

namespace InfinityTech.Rendering.RenderGraph
{
    [Flags]
    public enum EDepthAccess : byte
    {
        ReadOnlyDepth = 0x01,
        WriteDepth = 0x02,
        ReadOnlyStencil = 0x04,
        WriteStencil = 0x08,
        ReadOnly = ReadOnlyDepth | ReadOnlyStencil,
        Write = WriteDepth | WriteStencil
    }

    [Flags]
    internal enum ERGResourceType : byte
    {
        Buffer = 0,
        Texture = 1,
        Max = 2
    }

    // A graph resource reference. It is valid exactly when its generation is nonzero; the generation must match the live
    // slot, so a handle from an earlier graph is rejected. Two handles name the same resource when all three fields match.
    internal struct RGResourceHandle : IEquatable<RGResourceHandle>
    {
        public int index
        {
            get;
            private set;
        }
        public ERGResourceType type
        {
            get;
            private set;
        }
        public ushort generation
        {
            get;
            private set;
        }
        public int iType { get { return (int)type; } }

        internal RGResourceHandle(int value, ERGResourceType type, ushort generation)
        {
            index = value;
            this.type = type;
            this.generation = generation;
        }

        public bool IsValid() => generation != 0;
        public bool Equals(RGResourceHandle otherHandle) => index == otherHandle.index && type == otherHandle.type && generation == otherHandle.generation;
        public override bool Equals(object obj) => obj is RGResourceHandle otherHandle && Equals(otherHandle);
        public override int GetHashCode() => ((int)type << 24) ^ (index << 8) ^ generation;
    }

    public struct RGBufferHandle
    {
        internal RGResourceHandle handle;

        internal RGBufferHandle(int handle, ushort generation)
        {
            this.handle = new RGResourceHandle(handle, ERGResourceType.Buffer, generation);
        }

        public bool IsValid() => handle.IsValid();
    }

    public struct RGTextureHandle
    {
        internal RGResourceHandle handle;

        internal RGTextureHandle(int handle, ushort generation)
        {
            this.handle = new RGResourceHandle(handle, ERGResourceType.Texture, generation);
        }

        public bool IsValid() => handle.IsValid();
    }

    internal class IRGResource
    {
        public bool imported;
        internal ResourceUsage usage;
        internal bool recordingLease;
        // Acquisition generation of the pooled resource; returned with it so the pool rejects a stale return.
        internal int poolLease;
        internal ushort generation;

        public virtual void Reset()
        {
            imported = false;
            usage = null;
            recordingLease = false;
            poolLease = 0;
        }

        public virtual string GetName()
        {
            return "";
        }
    }

    internal class RGResource<DescType, ResType> : IRGResource where DescType : struct where ResType : class
    {
        public ResType resource;
        public DescType descriptor;

        protected RGResource()
        {

        }

        public override void Reset()
        {
            base.Reset();
            resource = null;
            descriptor = default;
        }
    }

    internal class RGBuffer : RGResource<BufferDescriptor, GraphicsBuffer>
    {
        public override string GetName()
        {
            return descriptor.name;
        }
    }

    internal class RGTexture : RGResource<TextureDescriptor, RTHandle>
    {
        internal bool hasExplicitDescriptor;
        internal bool isBackbuffer;
        internal bool hasPhysicalIdentity;
        internal RenderTargetIdentifier physicalIdentity;
        internal int physicalTextureIndex = -1;

        public override void Reset()
        {
            base.Reset();
            hasExplicitDescriptor = false;
            isBackbuffer = false;
            hasPhysicalIdentity = false;
            physicalIdentity = default;
            physicalTextureIndex = -1;
        }

        public override string GetName()
        {
            return descriptor.name;
        }
    }

    internal class RGResourceFactory
    {
        internal readonly RGProfiles profiles = new RGProfiles();
        private readonly ResourcePool m_Pool;
        private readonly bool m_OwnsPool;
        internal TextureCapacityContext textureCapacity;
        internal readonly RGConstantStaging constants = new RGConstantStaging();
        private readonly List<TextureHandle> m_RetiredTextures = new List<TextureHandle>();
        private readonly List<BufferHandle> m_RetiredBuffers = new List<BufferHandle>();
        internal int RetiredResourceCount => m_RetiredTextures.Count + m_RetiredBuffers.Count;
        private readonly Dictionary<GraphicsBuffer, int> m_ImportedBuffers = new Dictionary<GraphicsBuffer, int>();
        private readonly Dictionary<RenderTargetIdentifier, int> m_ImportedTextures = new Dictionary<RenderTargetIdentifier, int>();
        private readonly List<RTHandle> m_Backbuffers = new List<RTHandle>(1);
        private int m_BackbufferCount;
        private readonly List<int> m_BackbufferViewIndices = new List<int>(4);
        // Slot objects survive Clear with their generation, so a slot reused next frame cannot match a handle from the previous graph.
        private DynamicArray<IRGResource>[] m_Resources = new DynamicArray<IRGResource>[(int)ERGResourceType.Max];

        public RGResourceFactory(ResourcePool pool = null)
        {
            m_OwnsPool = pool == null;
            m_Pool = pool ?? new ResourcePool();
            for (int i = 0; i < (int)ERGResourceType.Max; ++i)
            {
                m_Resources[i] = new DynamicArray<IRGResource>();
            }
        }

        // The one checked lookup: every handle-taking accessor resolves through it.
        private IRGResource Resolve(in RGResourceHandle handle, string api)
        {
            RequireLive(handle, api);
            return m_Resources[handle.iType][handle.index];
        }

        // A handle to the live slot, for compile code that walks resources by index.
        internal RGResourceHandle LiveHandle(ERGResourceType type, int index)
            => new RGResourceHandle(index, type, m_Resources[(int)type][index].generation);

        internal void RequireLive(in RGResourceHandle handle, string api)
        {
            if (!handle.IsValid()
                || (uint)handle.iType >= (uint)m_Resources.Length
                || handle.index < 0
                || handle.index >= m_Resources[handle.iType].size
                || m_Resources[handle.iType][handle.index].generation != handle.generation)
            {
                throw new InvalidOperationException($"{api} received a resource from a previous graph.");
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal RTHandle GetTexture(in RGTextureHandle textureHandle)
        {
            return GetTextureResource(textureHandle.handle).resource;
        }

        private static void RetainRecording(IRGResource resource, ResourceUsage usage)
        {
            resource.usage = usage;
            if (usage == null)
            {
                return;
            }
            usage.RetainRecording();
            resource.recordingLease = true;
        }
        private static void ReleaseRecording(IRGResource resource)
        {
            if (!resource.recordingLease)
            {
                return;
            }
            resource.usage.ReleaseRecording();
            resource.recordingLease = false;
        }
        internal bool IsPoolTracked(RGResourceHandle handle) => m_Resources[handle.iType][handle.index].usage != null;
        internal void QueueAttempt(IRGPass pass, bool asyncCompute, ResourceReuseFence fence)
        {
            for (int type = 0; type < (int)ERGResourceType.Max; ++type)
            {
                foreach (var handle in pass.resourceReadLists[type])
                {
                    m_Pool.QueueAttempt(m_Resources[type][handle.index].usage, asyncCompute, fence);
                }
                foreach (var handle in pass.resourceWriteLists[type])
                {
                    m_Pool.QueueAttempt(m_Resources[type][handle.index].usage, asyncCompute, fence);
                }
            }
        }
        internal void SubmissionUncertain() => m_Pool.SubmissionUncertain();

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal void BeginRender()
        {
            m_Pool.EnsureRecording();
        }

#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
        // The pass whose execute function is recording; set only around IRGPass.Execute. Encoder binders check every graph
        // handle against it, so a texture bound without ReadTexture / WriteTexture fails instead of reading an attachment
        // the compiler did not order (for example the depth of a native group the pass joined).
        internal IRGPass executingPass;

        // Textures must be declared sampled (ReadTexture / WriteTexture) or pass-local; buffers and constants must be read,
        // written or pass-local. Attachments alone do not declare a shader binding.
        internal void RequireDeclaredBinding(in RGResourceHandle handle)
        {
            IRGPass pass = executingPass;
            if (pass == null || !handle.IsValid() || (uint)handle.iType >= (uint)ERGResourceType.Max)
            {
                return;
            }
            bool declared = ContainsHandle(pass.temporalResourceList[handle.iType], handle);
            if (!declared && handle.type == ERGResourceType.Texture)
            {
                declared = ContainsHandle(pass.sampledResources, handle);
            }
            else if (!declared)
            {
                declared = ContainsHandle(pass.resourceReadLists[handle.iType], handle) || ContainsHandle(pass.resourceWriteLists[handle.iType], handle);
            }
            if (!declared)
            {
                bool live = handle.index < m_Resources[handle.iType].size && m_Resources[handle.iType][handle.index].generation == handle.generation;
                string resourceName = live ? GetResourceName(handle) : handle.type + " " + handle.index;
                string declaration = handle.type == ERGResourceType.Texture ? "ReadTexture or WriteTexture" : "ReadBuffer, WriteBuffer or WriteConstants";
                throw new InvalidOperationException($"'{pass.name}' binds '{resourceName}' without declaring it; declare it with {declaration} when recording the pass.");
            }
        }

        private static bool ContainsHandle(List<RGResourceHandle> handles, in RGResourceHandle handle)
        {
            for (int i = 0; i < handles.Count; ++i)
            {
                if (handles[i].Equals(handle))
                {
                    return true;
                }
            }
            return false;
        }
#endif

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal string GetResourceName(in RGResourceHandle handle)
        {
            return m_Resources[handle.iType][handle.index].GetName();
        }

        internal int GetResourceCount(int type) => m_Resources[type].size;

        internal int GetPhysicalTextureIndex(int index)
        {
            RGTexture texture = (RGTexture)m_Resources[(int)ERGResourceType.Texture][index];
            return texture.physicalTextureIndex >= 0 ? texture.physicalTextureIndex : index;
        }

        internal bool TryGetPhysicalTextureIdentity(int index, out RenderTargetIdentifier identity)
        {
            RGTexture texture = (RGTexture)m_Resources[(int)ERGResourceType.Texture][index];
            identity = texture.physicalIdentity;
            return texture.hasPhysicalIdentity;
        }

#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
        internal RGResourceSnapshot DescribeResource(int type, int index)
        {
            IRGResource resource = m_Resources[type][index];
            var entry = new RGResourceSnapshot
            {
                type = (ERGResourceType)type,
                index = index,
                name = resource.GetName(),
                imported = resource.imported,
                firstUse = -1,
                lastUse = -1,
                createPass = -1,
                releasePass = -1,
                physicalTextureIndex = -1
            };
            if (resource is RGTexture texture)
            {
                TextureDescriptor descriptor = texture.descriptor;
                if (texture.hasPhysicalIdentity)
                {
                    entry.physicalTextureIndex = texture.physicalTextureIndex;
                }
                if (string.IsNullOrEmpty(entry.name) && texture.resource != null)
                {
                    entry.name = texture.resource.name;
                }
                entry.width = descriptor.width;
                entry.height = descriptor.height;
                entry.slices = descriptor.slices;
                entry.capacityWidth = descriptor.physicalWidth;
                entry.capacityHeight = descriptor.physicalHeight;
                entry.format = descriptor.colorFormat != GraphicsFormat.None ? descriptor.colorFormat : descriptor.depthStencilFormat;
                entry.memoryless = descriptor.memoryless != RenderTextureMemoryless.None;
                entry.estimatedBytes = texture.imported ? 0 : descriptor.EstimateBytes();
            }
            else if (resource is RGBuffer buffer)
            {
                entry.width = buffer.descriptor.count;
                entry.height = buffer.descriptor.stride;
                entry.estimatedBytes = buffer.imported ? 0 : buffer.descriptor.EstimateBytes();
            }
            if (string.IsNullOrEmpty(entry.name))
            {
                entry.name = resource is RGBuffer ? "(unnamed buffer)" : "(unnamed texture)";
            }
            return entry;
        }
#endif

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal bool IsResourceImported(in RGResourceHandle handle)
        {
            return m_Resources[handle.iType][handle.index].imported;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private int AddNewResource<ResType>(int type, DynamicArray<IRGResource> resourceArray, out ResType outRes) where ResType : IRGResource, new()
        {
            int result = resourceArray.size;
            resourceArray.Resize(resourceArray.size + 1, true);
            if (resourceArray[result] == null)
            {
                resourceArray[result] = new ResType();
            }

            outRes = resourceArray[result] as ResType;
            outRes.Reset();
            // Zero is the invalid generation; wrapping skips it.
            outRes.generation = outRes.generation == ushort.MaxValue ? (ushort)1 : (ushort)(outRes.generation + 1);
            return result;
        }

        // The checked texture lookup for encoders: rejects a handle kept from an earlier graph and a texture with no live resource.
        internal RGTexture ResolveTexture(in RGTextureHandle textureHandle)
        {
            RGTexture texture = GetTextureResource(textureHandle.handle);
            if (texture.resource == null)
                throw new InvalidOperationException($"Graph texture '{texture.GetName()}' has no live resource.");
            return texture;
        }

        internal RGBuffer ResolveBuffer(in RGBufferHandle bufferHandle)
        {
            RGBuffer buffer = GetBufferResource(bufferHandle.handle);
            if (buffer.resource == null)
                throw new InvalidOperationException($"Graph buffer '{buffer.GetName()}' has no live resource.");
            return buffer;
        }

        private RGBufferHandle BufferHandle(int index)
        {
            return new RGBufferHandle(index, m_Resources[(int)ERGResourceType.Buffer][index].generation);
        }

        internal RGTextureHandle TextureHandle(int index)
        {
            return new RGTextureHandle(index, m_Resources[(int)ERGResourceType.Texture][index].generation);
        }

        internal RGBufferHandle ImportBuffer(in BufferHandle bufferHandle)
        {
            if (bufferHandle.buffer == null || !bufferHandle.buffer.IsValid())
                throw new ArgumentException("Cannot import an invalid buffer.", nameof(bufferHandle));
            if (m_ImportedBuffers.TryGetValue(bufferHandle.buffer, out int existing))
            {
                return BufferHandle(existing);
            }
            int index = AddNewResource((int)ERGResourceType.Buffer, m_Resources[(int)ERGResourceType.Buffer], out RGBuffer resource);
            m_ImportedBuffers.Add(bufferHandle.buffer, index);
            resource.resource = bufferHandle.buffer;
            RetainRecording(resource, m_Pool.BufferUsage(bufferHandle.buffer));
            resource.descriptor = bufferHandle.descriptor;
            resource.imported = true;
            return BufferHandle(index);
        }

        internal RGBufferHandle ImportBuffer(GraphicsBuffer buffer, string name)
        {
            if (buffer == null || !buffer.IsValid())
                throw new ArgumentException("Cannot import an invalid GraphicsBuffer.", nameof(buffer));
            if (m_ImportedBuffers.TryGetValue(buffer, out int existing))
            {
                return BufferHandle(existing);
            }
            int index = AddNewResource((int)ERGResourceType.Buffer, m_Resources[(int)ERGResourceType.Buffer], out RGBuffer resource);
            m_ImportedBuffers.Add(buffer, index);
            resource.resource = buffer;
            resource.descriptor = new BufferDescriptor(buffer.count, buffer.stride, buffer.target) { name = name };
            resource.imported = true;
            return BufferHandle(index);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal RGBufferHandle CreateBuffer(in BufferDescriptor descriptor)
        {
            int newHandle = AddNewResource((int)ERGResourceType.Buffer, m_Resources[(int)ERGResourceType.Buffer], out RGBuffer rdgBuffer);
            rdgBuffer.descriptor = descriptor;
            return BufferHandle(newHandle);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private RGBuffer GetBufferResource(in RGResourceHandle handle)
        {
            return (RGBuffer)Resolve(handle, "RGBufferHandle");
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal BufferDescriptor GetBufferDescriptor(in RGResourceHandle handle)
        {
            return GetBufferResource(handle).descriptor;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal RGTextureHandle ImportTexture(RTHandle rt)
        {
            if (rt == null)
            {
                throw new ArgumentNullException(nameof(rt));
            }
            var identity = rt.rt != null ? new RenderTargetIdentifier(rt.rt) : rt.nameID;
            if (m_ImportedTextures.TryGetValue(identity, out int existing))
            {
                return TextureHandle(existing);
            }
            int newHandle = AddNewResource((int)ERGResourceType.Texture, m_Resources[(int)ERGResourceType.Texture], out RGTexture rdgTexture);
            m_ImportedTextures.Add(identity, newHandle);
            rdgTexture.resource = rt;
            RetainRecording(rdgTexture, m_Pool.TextureUsage(rt));
            if (rt.rt != null)
            {
                var texture = rt.rt;
                rdgTexture.descriptor = new TextureDescriptor(texture.width, texture.height, texture.volumeDepth)
                {
                    name = rt.name, colorFormat = texture.graphicsFormat, depthStencilFormat = texture.depthStencilFormat,
                    dimension = texture.dimension, filterMode = texture.filterMode, wrapMode = texture.wrapMode,
                    useMipMap = texture.useMipMap, autoGenerateMips = texture.autoGenerateMips,
                    enableRandomWrite = texture.enableRandomWrite, msaaSamples = (EMSAASamples)texture.antiAliasing
                };
            }
            rdgTexture.imported = true;
            rdgTexture.hasPhysicalIdentity = true;
            rdgTexture.physicalIdentity = identity;
            rdgTexture.physicalTextureIndex = newHandle;
            return TextureHandle(newHandle);
        }

        internal RGTextureHandle ImportTexture(RTHandle rt, in TextureDescriptor descriptor)
        {
            RGTextureHandle referenceHandle = ImportTexture(rt);
            RGTexture resource = GetTextureResource(referenceHandle.handle);
            SetImportedTextureDescriptor(resource, descriptor);
            return referenceHandle;
        }

        private static bool DescriptorMatchesIgnoreName(in TextureDescriptor current, in TextureDescriptor requested)
        {
            TextureDescriptor comparable = current;
            comparable.name = requested.name;
            return comparable.Equals(requested);
        }

        private static void SetImportedTextureDescriptor(RGTexture resource, in TextureDescriptor descriptor)
        {
            if (resource.hasExplicitDescriptor && !DescriptorMatchesIgnoreName(resource.descriptor, descriptor))
            {
                throw new InvalidOperationException("The same imported texture cannot have conflicting logical views in one graph.");
            }
            resource.descriptor = descriptor;
            resource.hasExplicitDescriptor = true;
        }

        private RGTextureHandle AddBackbufferView(in RenderTargetIdentifier backBuffer, in TextureDescriptor descriptor, RTHandle wrapper, int physicalTextureIndex)
        {
            int newHandle = AddNewResource((int)ERGResourceType.Texture, m_Resources[(int)ERGResourceType.Texture], out RGTexture texResource);
            texResource.resource = wrapper;
            texResource.descriptor = descriptor;
            texResource.hasExplicitDescriptor = true;
            texResource.imported = true;
            texResource.isBackbuffer = true;
            texResource.hasPhysicalIdentity = true;
            texResource.physicalIdentity = backBuffer;
            texResource.physicalTextureIndex = physicalTextureIndex >= 0 ? physicalTextureIndex : newHandle;
            if (physicalTextureIndex < 0)
            {
                m_ImportedTextures.Add(backBuffer, newHandle);
            }
            m_BackbufferViewIndices.Add(newHandle);
            return TextureHandle(newHandle);
        }

        // The backbuffer has no owning RenderTexture, so it can only be bound as a RenderTargetIdentifier.
        // A wrapper is leased to one distinct identifier until the graph finishes recording commands.
        // Distinct logical descriptors targeting the same physical backbuffer allocate distinct handles
        // while sharing physicalIdentity/physicalTextureIndex for hazard and sync tracking.
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal RGTextureHandle ImportBackbuffer(in RenderTargetIdentifier backBuffer, in TextureDescriptor descriptor)
        {
            if (m_ImportedTextures.TryGetValue(backBuffer, out int existing))
            {
                RGTexture existingTexture = (RGTexture)m_Resources[(int)ERGResourceType.Texture][existing];
                if (!existingTexture.isBackbuffer)
                {
                    SetImportedTextureDescriptor(existingTexture, descriptor);
                    return TextureHandle(existing);
                }
                if (DescriptorMatchesIgnoreName(existingTexture.descriptor, descriptor))
                {
                    return TextureHandle(existing);
                }
                for (int i = 0; i < m_BackbufferViewIndices.Count; ++i)
                {
                    int viewIndex = m_BackbufferViewIndices[i];
                    RGTexture viewTexture = (RGTexture)m_Resources[(int)ERGResourceType.Texture][viewIndex];
                    if (viewTexture.physicalIdentity.Equals(backBuffer) && DescriptorMatchesIgnoreName(viewTexture.descriptor, descriptor))
                    {
                        return TextureHandle(viewIndex);
                    }
                }
                return AddBackbufferView(backBuffer, descriptor, existingTexture.resource, existing);
            }
            RTHandle wrapper;
            if (m_BackbufferCount == m_Backbuffers.Count)
            {
                wrapper = RTHandles.Alloc(backBuffer, "Backbuffer");
                m_Backbuffers.Add(wrapper);
            }
            else
            {
                wrapper = m_Backbuffers[m_BackbufferCount];
                RTHandleStaticHelpers.SetRTHandleUserManagedWrapper(ref wrapper, backBuffer);
            }
            ++m_BackbufferCount;

            return AddBackbufferView(backBuffer, descriptor, wrapper, -1);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal RGTextureHandle CreateTexture(in TextureDescriptor descriptor)
        {
            int newHandle = AddNewResource((int)ERGResourceType.Texture, m_Resources[(int)ERGResourceType.Texture], out RGTexture rdgTexture);
            rdgTexture.descriptor = textureCapacity.Resolve(descriptor);
            return TextureHandle(newHandle);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private RGTexture GetTextureResource(in RGResourceHandle handle)
        {
            return (RGTexture)Resolve(handle, "RGTextureHandle");
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal TextureDescriptor GetTextureDescriptor(in RGResourceHandle handle)
        {
            return GetTextureResource(handle).descriptor;
        }

        internal void SetTextureDescriptor(int index, in TextureDescriptor descriptor)
        {
            ((RGTexture)m_Resources[(int)ERGResourceType.Texture][index]).descriptor = descriptor;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal void CreateBufferResource(ref RGContext graphContext, in int index, bool asyncCompute)
        {
            RGBuffer resource = m_Resources[(int)ERGResourceType.Buffer][index] as RGBuffer;

            if (!resource.imported)
            {
                var desc = resource.descriptor;

                BufferHandle pooledHandle = m_Pool.GetBuffer(desc, true, asyncCompute, out ResourceReuseFence reuseFence);
                resource.resource = pooledHandle.buffer;
                resource.poolLease = pooledHandle.lease;
                reuseFence.Wait(graphContext.cmdBuffer, asyncCompute);
                RetainRecording(resource, m_Pool.BufferUsage(resource.resource));
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal void ReleaseBufferResource(int index, ResourceReuseFence reuseFence = default)
        {
            RGBuffer resource = m_Resources[(int)ERGResourceType.Buffer][index] as RGBuffer;

            if (!resource.imported)
            {
                if (resource.resource == null)
                    throw new InvalidOperationException($"Tried to release a compute buffer ({resource.descriptor.name}) that was never created. Check that there is at least one pass writing to it first.");

                ReleaseRecording(resource);
                m_Pool.ReleaseBuffer(new BufferHandle(resource.poolLease, resource.descriptor, resource.resource), reuseFence);
                resource.poolLease = 0;
                resource.resource = null;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal void CreateTextureResource(ref RGContext graphContext, int index, bool asyncCompute)
        {
            RGTexture resource = m_Resources[(int)ERGResourceType.Texture][index] as RGTexture;

            if (!resource.imported)
            {
                var desc = resource.descriptor;

                TextureHandle pooledHandle = m_Pool.GetTexture(desc, true, asyncCompute, out ResourceReuseFence reuseFence);
                resource.resource = pooledHandle.texture;
                resource.poolLease = pooledHandle.lease;
                reuseFence.Wait(graphContext.cmdBuffer, asyncCompute);
                RetainRecording(resource, m_Pool.TextureUsage(resource.resource));
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal void ReleaseTextureResource(int index, ResourceReuseFence reuseFence = default)
        {
            RGTexture resource = m_Resources[(int)ERGResourceType.Texture][index] as RGTexture;

            if (!resource.imported)
            {
                if (resource.resource == null)
                    throw new InvalidOperationException($"Tried to release a texture ({resource.descriptor.name}) that was never created. Check that there is at least one pass writing to it first.");

                ReleaseRecording(resource);
                m_Pool.ReleaseTexture(new TextureHandle(resource.poolLease, resource.descriptor, resource.resource), reuseFence);
                resource.poolLease = 0;
                resource.resource = null;
            }
        }

        internal void TruncateFrom(int bufferCount, int textureCount)
        {
            DynamicArray<IRGResource> buffers = m_Resources[(int)ERGResourceType.Buffer];
            DynamicArray<IRGResource> textures = m_Resources[(int)ERGResourceType.Texture];
            if (bufferCount < 0 || bufferCount > buffers.size)
            {
                throw new ArgumentOutOfRangeException(nameof(bufferCount), bufferCount, $"Buffer count {bufferCount} is outside [0, {buffers.size}].");
            }
            if (textureCount < 0 || textureCount > textures.size)
            {
                throw new ArgumentOutOfRangeException(nameof(textureCount), textureCount, $"Texture count {textureCount} is outside [0, {textures.size}].");
            }
            for (int i = buffers.size - 1; i >= bufferCount; --i)
            {
                RGBuffer buffer = (RGBuffer)buffers[i];
                if (buffer.imported && buffer.resource != null)
                {
                    if (m_ImportedBuffers.TryGetValue(buffer.resource, out int registered) && registered == i)
                    {
                        m_ImportedBuffers.Remove(buffer.resource);
                    }
                }
                else if (!buffer.imported && buffer.resource != null)
                {
                    m_RetiredBuffers.Add(new BufferHandle(buffer.poolLease, buffer.descriptor, buffer.resource));
                    buffer.resource = null;
                }
                ReleaseRecording(buffer);
                // Keep generation intact so handles from the discarded scope remain stale if this slot is reused.
                buffer.Reset();
            }
            if (bufferCount < buffers.size)
            {
                buffers.Resize(bufferCount, true);
            }

            for (int i = textures.size - 1; i >= textureCount; --i)
            {
                RGTexture texture = (RGTexture)textures[i];
                if (texture.imported && texture.hasPhysicalIdentity)
                {
                    if (m_ImportedTextures.TryGetValue(texture.physicalIdentity, out int registered) && registered == i)
                    {
                        m_ImportedTextures.Remove(texture.physicalIdentity);
                    }
                    if (texture.isBackbuffer && texture.physicalTextureIndex == i)
                    {
                        --m_BackbufferCount;
                    }
                }
                else if (!texture.imported && texture.resource != null)
                {
                    m_RetiredTextures.Add(new TextureHandle(texture.poolLease, texture.descriptor, texture.resource));
                    texture.resource = null;
                }
                ReleaseRecording(texture);
                texture.Reset();
            }
            for (int i = m_BackbufferViewIndices.Count - 1; i >= 0; --i)
            {
                if (m_BackbufferViewIndices[i] >= textureCount)
                {
                    m_BackbufferViewIndices.RemoveAt(i);
                }
            }
            if (textureCount < textures.size)
            {
                textures.Resize(textureCount, true);
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal void Clear()
        {
            constants.Clear();
            m_ImportedBuffers.Clear();
            m_ImportedTextures.Clear();
            m_BackbufferViewIndices.Clear();
            m_BackbufferCount = 0;
            // A failed graph may never reach compiled last-use releases. Preserve those allocations
            // outside the reusable pool until the enclosing frame has been submitted.
            for (int i = 0; i < m_Resources[(int)ERGResourceType.Texture].size; i++)
            {
                RGTexture texture = (RGTexture)m_Resources[(int)ERGResourceType.Texture][i];
                if (!texture.imported && texture.resource != null)
                {
                    m_RetiredTextures.Add(new TextureHandle(texture.poolLease, texture.descriptor, texture.resource));
                    texture.resource = null;
                }
            }
            for (int i = 0; i < m_Resources[(int)ERGResourceType.Buffer].size; i++)
            {
                RGBuffer buffer = (RGBuffer)m_Resources[(int)ERGResourceType.Buffer][i];
                if (!buffer.imported && buffer.resource != null)
                {
                    m_RetiredBuffers.Add(new BufferHandle(buffer.poolLease, buffer.descriptor, buffer.resource));
                    buffer.resource = null;
                }
            }
            for (int type = 0; type < (int)ERGResourceType.Max; ++type)
            {
                for (int i = 0; i < m_Resources[type].size; ++i)
                {
                    ReleaseRecording(m_Resources[type][i]);
                }
                m_Resources[type].Clear();
            }
        }

        internal void FlushRetired(ResourceReuseFence reuseFence = default)
        {
            foreach (TextureHandle textureHandle in m_RetiredTextures)
                m_Pool.ReleaseTexture(textureHandle, reuseFence);
            foreach (BufferHandle bufferHandle in m_RetiredBuffers)
                m_Pool.ReleaseBuffer(bufferHandle, reuseFence);
            m_RetiredTextures.Clear();
            m_RetiredBuffers.Clear();
        }

        internal void Dispose()
        {
            foreach (RTHandle wrapper in m_Backbuffers)
            {
                RTHandles.Release(wrapper);
            }
            m_Backbuffers.Clear();
            m_BackbufferCount = 0;
            m_BackbufferViewIndices.Clear();

            FlushRetired();
            constants.Dispose();
            if (m_OwnsPool)
            {
                m_Pool.Dispose();
            }
        }
    }
}
