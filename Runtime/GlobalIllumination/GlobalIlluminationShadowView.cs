using System.Runtime.InteropServices;
using UnityEngine;

namespace InfinityTech.Rendering.GlobalIllumination
{
    /// <summary>
    /// One light view of the ShadowMap visibility producer: its tile of the frame's transient depth atlas and how the resolve
    /// projects a surfel into it (the shadow passes' convention: clip from worldToShadow, uv = ndc.xy / 2 + 1/2, flipped on
    /// platforms whose uv starts at the top, the stored depth compared as the platform orders it).
    /// </summary>
    // GPU-RECORD: GlobalIlluminationShadowView Shaders/Library/GlobalIllumination/GlobalIlluminationRecords.hlsl
    [StructLayout(LayoutKind.Sequential)]
    public struct GlobalIlluminationShadowView
    {
        // GL.GetGPUProjectionMatrix(projection, true) * view.
        public Matrix4x4 worldToShadow;
        // xy = the tile's first texel, zw = its size, in atlas texels (whole numbers: the resolve loads texels).
        public Vector4 tileRect;
        // x = world size of one texel at unit distance (perspective) or anywhere (orthographic), y = 1 orthographic,
        // z = tile resolution in texels, w = platform flags (1: reversed depth, 2: uv starts at the top).
        public Vector4 parameters;
    }
}
