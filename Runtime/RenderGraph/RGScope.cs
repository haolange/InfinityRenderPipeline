using System;
using UnityEngine.Rendering;
using InfinityTech.Rendering.GPUResource;

namespace InfinityTech.Rendering.RenderGraph
{
    public enum ERGSchedulingBoundary : byte
    {
        None = 0,
        OrderedScope = 1
    }

    public readonly struct RGScopeId : IEquatable<RGScopeId>
    {
        public static readonly RGScopeId Root = new RGScopeId(0);

        public readonly int value;

        public RGScopeId(int value)
        {
            this.value = value;
        }

        public bool IsRoot => value == 0;

        public bool Equals(RGScopeId other) => value == other.value;
        public override bool Equals(object obj) => obj is RGScopeId other && Equals(other);
        public override int GetHashCode() => value;
        public override string ToString() => value.ToString();

        public static implicit operator int(RGScopeId id) => id.value;
        public static bool operator ==(RGScopeId a, RGScopeId b) => a.value == b.value;
        public static bool operator !=(RGScopeId a, RGScopeId b) => a.value != b.value;
    }

    internal struct RGScopeRecord
    {
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
        public UnityEngine.EntityId debugTarget;
#endif
        public RGScopeId id;
        public RGScopeId parentScopeId;
        public ProfilingSampler sampler;
        public TextureCapacityContext textureCapacity;
        public ERGSchedulingBoundary boundary;
        public int passStart;
        public int declaredPassStart;
        public int declarationIndexStart;
        public int bufferStart;
        public int textureStart;
        public int constantUnitStart;
        public int rendererListStart;
        public int profileScopeStart;
        public int openProfileScopeStart;
        public int extensionCheckpoint;
        public bool closed;
        public bool discarded;
        public bool completed;
        public Action<bool> onCompleted;
    }

    public struct RGScopeHandle : IDisposable
    {
        private readonly RGBuilder m_Builder;
        private readonly RGScopeId m_ScopeId;
        private readonly int m_GraphGeneration;
        private bool m_Disposed;

        public RGScopeId id => m_ScopeId;

        internal RGScopeHandle(RGBuilder builder, RGScopeId scopeId, int graphGeneration)
        {
            m_Builder = builder;
            m_ScopeId = scopeId;
            m_GraphGeneration = graphGeneration;
            m_Disposed = false;
        }

        public void Dispose()
        {
            if (m_Disposed || m_Builder == null)
            {
                return;
            }

            m_Disposed = true;
            m_Builder.EndScope(m_ScopeId, m_GraphGeneration);
        }
    }
}
