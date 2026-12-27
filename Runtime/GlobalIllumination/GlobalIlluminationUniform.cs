using System.Runtime.InteropServices;
using Unity.Mathematics;
using UnityEngine;

namespace InfinityTech.Rendering.GlobalIllumination
{
    /// <summary>The solver's and the receivers' constants: page and brick addressing, atlas size, gather count and biases.</summary>
    // GPU-RECORD: GlobalIlluminationUniform Shaders/Library/GlobalIllumination/GlobalIlluminationCommon.hlsl
    [StructLayout(LayoutKind.Sequential)]
    public struct GlobalIlluminationUniform
    {
        // x = 1 / page size, y = index resolution, z = finest brick size, w = finest probe spacing.
        public Vector4 pageParams;
        // xyz = 1 / brick atlas size in texels, w = gather direction count.
        public Vector4 atlasParams;
        // xyz = brick atlas size in bricks, w = level count.
        public uint4 atlasBricks;
        // x = normal bias, y = view bias (finest spacings), z = 1 when receivers sample the field, w unused.
        public Vector4 biasParams;
        // x = solve index, y = page record capacity, zw unused.
        public uint4 frameParams;

        public static GlobalIlluminationUniform Create(in GlobalIlluminationProfile profile, in GlobalIlluminationCapacity capacity, bool sampling, int solveIndex)
        {
            int texelsX = capacity.atlasBricksX * BrickLayout.ProbesPerAxis;
            int texelsY = capacity.atlasBricksY * BrickLayout.ProbesPerAxis;
            int texelsZ = capacity.atlasBricksZ * BrickLayout.ProbesPerAxis;
            return new GlobalIlluminationUniform
            {
                pageParams = new Vector4(1.0f / PageAddress.PageSize, profile.indexResolution, profile.finestBrickSize, profile.finestSpacing),
                atlasParams = new Vector4(1.0f / texelsX, 1.0f / texelsY, 1.0f / texelsZ, profile.gatherDirectionCount),
                atlasBricks = new uint4((uint)capacity.atlasBricksX, (uint)capacity.atlasBricksY, (uint)capacity.atlasBricksZ, (uint)profile.levelCount),
                biasParams = new Vector4(0.3f, 0.1f, sampling ? 1.0f : 0.0f, 0.0f),
                frameParams = new uint4((uint)solveIndex, (uint)capacity.transportPages, 0u, 0u),
            };
        }
    }
}
