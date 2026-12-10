using System;

namespace InfinityTech.Rendering.GlobalIllumination
{
    /// <summary>
    /// The reference of the shadow-map visibility backend's resolve: 3x3 percentage-closer filtering of a receiver against a
    /// depth map storing the distance to the light (larger is farther), taps spaced by the filter radius in texels and clamped
    /// to the map. The receiver offset along its normal (1.5 texels in world units) is applied by the caller before
    /// projection; both visibility backends use the same receiver offset.
    /// </summary>
    public static class VisibilityResolve
    {
        public const float ReceiverOffsetTexels = 1.5f;

        // u, v in [0, 1]; returns the lit fraction in [0, 1].
        public static float PercentageCloser(ReadOnlySpan<float> depth, int resolution, float u, float v, float receiverDistance, float radiusTexels)
        {
            int lit = 0;
            for (int j = -1; j <= 1; ++j)
            {
                for (int i = -1; i <= 1; ++i)
                {
                    int x = Math.Clamp((int)MathF.Floor(u * resolution + i * radiusTexels), 0, resolution - 1);
                    int y = Math.Clamp((int)MathF.Floor(v * resolution + j * radiusTexels), 0, resolution - 1);
                    if (receiverDistance <= depth[y * resolution + x])
                    {
                        lit++;
                    }
                }
            }
            return lit / 9.0f;
        }
    }
}
