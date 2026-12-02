using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Experimental.Rendering;
using InfinityTech.Rendering.GPUResource;

namespace InfinityTech.Rendering.Pipeline
{
    internal static class ScreenSpaceRadiance
    {
        internal static TextureDescriptor CreateDescriptor(int width, int height, string name, int divisor)
        {
            TextureDescriptor descriptor = TextureDescriptor.Create2D(name, width, height, EffectivePipelineConfiguration.SceneColorFormat,
                ETextureSizingDomain.Internal, divisor);
            descriptor.filterMode = FilterMode.Bilinear;
            return descriptor;
        }

        internal static TextureDescriptor CreateConfidenceDescriptor(int width, int height, string name, int divisor, FilterMode filter = FilterMode.Bilinear)
        {
            TextureDescriptor descriptor = TextureDescriptor.Create2D(name, width, height, GraphicsFormat.R8_UNorm,
                ETextureSizingDomain.Internal, divisor);
            descriptor.filterMode = filter;
            return descriptor;
        }

        internal static TextureDescriptor CreateConfidenceOcclusionDescriptor(int width, int height, string name, int divisor, FilterMode filter = FilterMode.Bilinear)
        {
            TextureDescriptor descriptor = TextureDescriptor.Create2D(name, width, height, GraphicsFormat.R8G8_UNorm,
                ETextureSizingDomain.Internal, divisor);
            descriptor.filterMode = filter;
            return descriptor;
        }

        internal static TextureDescriptor CreateVarianceDescriptor(int width, int height, string name, FilterMode filter, int divisor)
        {
            TextureDescriptor descriptor = TextureDescriptor.Create2D(name, width, height, GraphicsFormat.R8_UNorm,
                ETextureSizingDomain.Internal, divisor);
            descriptor.filterMode = filter;
            return descriptor;
        }
    }
}
