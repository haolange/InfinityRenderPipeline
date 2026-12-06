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
        readonly Hash128 imageHash;
        readonly GraphicsFormat format;
        readonly int width, height, mipCount, variant;

        public TextureSourceState(Texture texture) : this(texture, texture != null ? texture.width : 0, texture != null ? texture.height : 0, 0)
        {
        }

        public TextureSourceState(Texture texture, int width, int height, int variant)
        {
            imageHash = default;
#if UNITY_EDITOR
            if (texture != null)
            {
                imageHash = texture.imageContentsHash;
            }
#endif
            format = texture != null ? texture.graphicsFormat : GraphicsFormat.None;
            this.width = width;
            this.height = height;
            mipCount = texture != null ? texture.mipmapCount : 0;
            this.variant = variant;
        }

        public bool Equals(TextureSourceState other) => imageHash == other.imageHash && format == other.format
            && width == other.width && height == other.height && mipCount == other.mipCount && variant == other.variant;

        public override bool Equals(object obj) => obj is TextureSourceState other && Equals(other);

        public override int GetHashCode() => HashCode.Combine(imageHash, format, width, height, mipCount, variant);
    }
}
