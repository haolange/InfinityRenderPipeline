using System;
using Unity.Collections;
using System.Runtime.CompilerServices;
using InfinityTech.Rendering.GPUResource;

namespace InfinityTech.Rendering.RenderGraph
{
    internal class RGResourceMap<Type> where Type : unmanaged
    {
        internal NativeParallelHashMap<long, Type> m_ResourceMap;
        private NativeList<long> m_Keys;

        internal RGResourceMap()
        {
            m_ResourceMap = new NativeParallelHashMap<long, Type>(64, Allocator.Persistent);
            m_Keys = new NativeList<long>(64, Allocator.Persistent);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal void Set(in long key, in Type value)
        {
            if (m_ResourceMap.TryAdd(key, value))
            {
                m_Keys.Add(key);
            }
            else
            {
                m_ResourceMap[key] = value;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal bool TryGet(in long key, out Type value)
        {
            return m_ResourceMap.TryGetValue(key, out value);
        }

        internal bool Remove(in long key)
        {
            if (!m_ResourceMap.Remove(key))
            {
                return false;
            }
            for (int i = m_Keys.Length - 1; i >= 0; --i)
            {
                if (m_Keys[i] == key)
                {
                    m_Keys.RemoveAtSwapBack(i);
                    break;
                }
            }
            return true;
        }

        internal void RemoveScope(int scopeId)
        {
            for (int i = m_Keys.Length - 1; i >= 0; --i)
            {
                long key = m_Keys[i];
                if ((int)(key >> 32) == scopeId)
                {
                    m_ResourceMap.Remove(key);
                    m_Keys.RemoveAtSwapBack(i);
                }
            }
        }

        internal void Clear()
        {
            m_ResourceMap.Clear();
            m_Keys.Clear();
        }

        internal void Dispose()
        {
            m_ResourceMap.Dispose();
            m_Keys.Dispose();
        }
    }


    public class RGScoper
    {
        private RGBuilder m_RGBuilder;
        private RGResourceMap<RGBufferHandle> m_BufferMap;
        private RGResourceMap<RGTextureHandle> m_TextureMap;

        internal RGScoper(RGBuilder graphBuilder)
        {
            m_RGBuilder = graphBuilder;
            m_BufferMap = new RGResourceMap<RGBufferHandle>();
            m_TextureMap = new RGResourceMap<RGTextureHandle>();
        }

        private int CurrentScopeId => m_RGBuilder != null ? m_RGBuilder.currentScopeId : 0;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static long ScopedKey(int scopeId, int key) => ((long)scopeId << 32) | (uint)key;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool TryQueryBuffer(in int handle, out RGBufferHandle bufferHandle)
        {
            int scopeId = CurrentScopeId;
            if (m_BufferMap.TryGet(ScopedKey(scopeId, handle), out bufferHandle) && bufferHandle.IsValid())
            {
                return true;
            }

            if (scopeId != 0 && m_BufferMap.TryGet(ScopedKey(0, handle), out bufferHandle) && bufferHandle.IsValid())
            {
                return true;
            }

            bufferHandle = default;
            return false;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public RGBufferHandle QueryBuffer(in int handle)
        {
            if (!TryQueryBuffer(handle, out RGBufferHandle bufferHandle))
            {
                throw new InvalidOperationException($"RGScoper.QueryBuffer: {RGResourceKey.NameOf(handle)} is not registered in scope {CurrentScopeId} or root scope 0 this frame. Its producer did not record, or the consumer runs before it.");
            }

            return bufferHandle;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void RegisterBuffer(int handle, in RGBufferHandle bufferHandle)
        {
            int scopeId = CurrentScopeId;
            long scopedKey = ScopedKey(scopeId, handle);
            if (m_BufferMap.TryGet(scopedKey, out RGBufferHandle existingHandle) && existingHandle.IsValid() && !SameBufferHandle(existingHandle, bufferHandle))
            {
                throw new InvalidOperationException($"RGScoper.RegisterBuffer: {RGResourceKey.NameOf(handle)} already has a different owner in scope {scopeId} this frame.");
            }

            m_BufferMap.Set(scopedKey, bufferHandle);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public RGBufferHandle CreateBuffer(in int handle, in BufferDescriptor descriptor)
        {
            RGBufferHandle bufferHandle = m_RGBuilder.CreateBuffer(descriptor);
            RegisterBuffer(handle, bufferHandle);
            return bufferHandle;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool TryQueryTexture(in int handle, out RGTextureHandle textureHandle)
        {
            int scopeId = CurrentScopeId;
            if (m_TextureMap.TryGet(ScopedKey(scopeId, handle), out textureHandle) && textureHandle.IsValid())
            {
                return true;
            }

            if (scopeId != 0 && m_TextureMap.TryGet(ScopedKey(0, handle), out textureHandle) && textureHandle.IsValid())
            {
                return true;
            }

            textureHandle = default;
            return false;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public RGTextureHandle QueryTexture(in int handle)
        {
            if (!TryQueryTexture(handle, out RGTextureHandle textureHandle))
            {
                throw new InvalidOperationException($"RGScoper.QueryTexture: {RGResourceKey.NameOf(handle)} is not registered in scope {CurrentScopeId} or root scope 0 this frame. Its producer did not record, or the consumer runs before it.");
            }

            return textureHandle;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void RegisterTexture(int handle, in RGTextureHandle textureHandle)
        {
            int scopeId = CurrentScopeId;
            long scopedKey = ScopedKey(scopeId, handle);
            if (m_TextureMap.TryGet(scopedKey, out RGTextureHandle existingHandle) && existingHandle.IsValid() && !SameTextureHandle(existingHandle, textureHandle))
            {
                throw new InvalidOperationException($"RGScoper.RegisterTexture: {RGResourceKey.NameOf(handle)} already has a different owner in scope {scopeId} this frame.");
            }

            m_TextureMap.Set(scopedKey, textureHandle);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public RGTextureHandle CreateAndRegisterTexture(in int handle, in TextureDescriptor descriptor)
        {
            RGTextureHandle textureHandle = m_RGBuilder.CreateTexture(descriptor);
            RegisterTexture(handle, textureHandle);
            return textureHandle;
        }

        public void DiscardScope(int scopeId)
        {
            m_BufferMap.RemoveScope(scopeId);
            m_TextureMap.RemoveScope(scopeId);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Clear()
        {
            m_BufferMap.Clear();
            m_TextureMap.Clear();
        }

        public void Dispose()
        {
            m_BufferMap.Dispose();
            m_TextureMap.Dispose();
        }

        private static bool SameTextureHandle(in RGTextureHandle aHandle, in RGTextureHandle bHandle)
        {
            return aHandle.IsValid() && aHandle.handle.Equals(bHandle.handle);
        }

        private static bool SameBufferHandle(in RGBufferHandle aHandle, in RGBufferHandle bHandle)
        {
            return aHandle.IsValid() && aHandle.handle.Equals(bHandle.handle);
        }
    }
}
