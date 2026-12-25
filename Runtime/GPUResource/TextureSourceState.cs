using System;
using UnityEngine;
using UnityEngine.Experimental.Rendering;

namespace InfinityTech.Rendering.GPUResource
{
    /// <summary>
    /// What a texture held when an atlas copied it, beside its identity and Texture.updateCount: a reimport can keep both,
    /// so the Editor's contents hash, the format, the size and the mip count are part of the version. variant names how
    /// the atlas read it (a cookie's channels); 0 when it reads one way.
    /// </summary>
    internal readonly struct TextureSourceState : IEquatable<TextureSourceState>
    {
        private readonly Hash128 m_ImageHash;
        private readonly GraphicsFormat m_Format;
        private readonly int m_Width;
        private readonly int m_Height;
        private readonly int m_MipCount;
        private readonly int m_Variant;

        public TextureSourceState(Texture texture) : this(texture, texture != null ? texture.width : 0, texture != null ? texture.height : 0, 0)
        {
        }

        public TextureSourceState(Texture texture, int width, int height, int variant)
        {
            m_ImageHash = default;
#if UNITY_EDITOR
            if (texture != null)
            {
                m_ImageHash = texture.imageContentsHash;
            }
#endif
            m_Format = texture != null ? texture.graphicsFormat : GraphicsFormat.None;
            m_Width = width;
            m_Height = height;
            m_MipCount = texture != null ? texture.mipmapCount : 0;
            m_Variant = variant;
        }

        public bool Equals(TextureSourceState other) => m_ImageHash == other.m_ImageHash && m_Format == other.m_Format
            && m_Width == other.m_Width && m_Height == other.m_Height && m_MipCount == other.m_MipCount && m_Variant == other.m_Variant;

        public override bool Equals(object obj) => obj is TextureSourceState other && Equals(other);

        public override int GetHashCode() => HashCode.Combine(m_ImageHash, m_Format, m_Width, m_Height, m_MipCount, m_Variant);
    }
}
