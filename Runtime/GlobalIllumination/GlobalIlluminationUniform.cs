using System.Runtime.InteropServices;
using Unity.Mathematics;
using UnityEngine;

namespace InfinityTech.Rendering.GlobalIllumination
{
    /// <summary>The solver's and the receivers' constants: page and brick addressing, atlas size, gather count and biases.</summary>
    // GPU-RECORD: CBV_GlobalIlluminationUniform Shaders/Library/GlobalIllumination/GlobalIlluminationCommon.hlsl
    [StructLayout(LayoutKind.Sequential)]
    public struct GlobalIlluminationUniform
    {
        // x = 1 / page size, y = index resolution, z = finest brick size, w = finest probe spacing.
        public Vector4 pageParams;
        // xyz = 1 / brick atlas size in texels, w = gather direction count.
        public Vector4 atlasParams;
        // xyz = brick atlas size in bricks, w = level count.
        public uint4 atlasBricks;
        // x = normal bias, y = view bias (finest spacings), z = 1 when receivers sample the field, w = frame index.
        public Vector4 biasParams;

        public static GlobalIlluminationUniform Create(in GlobalIlluminationProfile profile, bool sampling, int frameIndex)
        {
            int texelsX = profile.atlasBricksX * BrickLayout.ProbesPerAxis;
            int texelsY = profile.atlasBricksY * BrickLayout.ProbesPerAxis;
            int texelsZ = profile.atlasBricksZ * BrickLayout.ProbesPerAxis;
            return new GlobalIlluminationUniform
            {
                pageParams = new Vector4(1.0f / PageAddress.PageSize, profile.indexResolution, profile.finestBrickSize, profile.finestSpacing),
                atlasParams = new Vector4(1.0f / texelsX, 1.0f / texelsY, 1.0f / texelsZ, profile.gatherDirectionCount),
                atlasBricks = new uint4((uint)profile.atlasBricksX, (uint)profile.atlasBricksY, (uint)profile.atlasBricksZ, (uint)profile.levelCount),
                biasParams = new Vector4(0.3f, 0.1f, sampling ? 1.0f : 0.0f, frameIndex),
            };
        }
    }
}
