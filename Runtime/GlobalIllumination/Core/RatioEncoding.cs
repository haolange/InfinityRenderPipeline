using System;
using System.Numerics;

namespace InfinityTech.Rendering.GlobalIllumination
{
    /// <summary>
    /// The UNorm8 encoding of a probe's first-order coefficient as a ratio to its zero-order coefficient (R19: a value in a
    /// bounded domain). Per color channel the three-vector r = L1 / L0 has length at most 1 for any non-negative radiance
    /// (|L1| <= L0); the clamp removes only estimation noise beyond that bound. The evaluated irradiance L0 + 2 L1.n can still
    /// dip below 0 behind a strongly directional probe, so every evaluation clamps it at 0. Each component stores
    /// k = round(127 r + 127 + dither) in [0, 254] as k/255 and decodes as u * 255/127 - 1, so 0 is exact. The dither is
    /// DitherUNorm8's spatial interleaved gradient noise.
    /// </summary>
    public static class RatioEncoding
    {
        public const float MinimumZeroOrder = 1e-6f;

        // The ratio vector of one channel, clamped to length 1.
        public static Vector3 Ratio(Vector3 firstOrder, float zeroOrder)
        {
            Vector3 ratio = firstOrder / Math.Max(zeroOrder, MinimumZeroOrder);
            float length = ratio.Length();
            return length > 1.0f ? ratio / length : ratio;
        }

        // dither in (-0.5, 0.5): DitherOffset of the texel. Returns k in [0, 254].
        public static byte Encode(float ratio, float dither)
        {
            float value = 127.0f * Math.Clamp(ratio, -1.0f, 1.0f) + 127.0f;
            // DitherUNorm8 dithers values strictly inside (0, 1); the top code stays 254 (the store clamps to 254/255).
            float dithered = value > 0.0f ? value + dither : value;
            return (byte)Math.Clamp((int)MathF.Round(dithered, MidpointRounding.ToEven), 0, 254);
        }

        public static float Decode(byte stored) => Decode(stored / 255.0f);

        // u: the sampled UNorm value (an interpolated one included).
        public static float Decode(float unorm) => unorm * (255.0f / 127.0f) - 1.0f;

        // The dither DitherUNorm8 adds before the store, in code units: (IGN(pixel + 0.5, frame 0) - 0.5); a 3D texel uses
        // pixel = texel.xy + texel.z * 17.
        public static float DitherOffset(int x, int y, int z)
        {
            float u = x + z * 17 + 0.5f;
            float v = y + z * 17 + 0.5f;
            return InterleavedGradientNoise(u, v) - 0.5f;
        }

        // Random.hlsl InterleavedGradientNoise at frame 0.
        internal static float InterleavedGradientNoise(float u, float v)
        {
            float inner = Frac(u * 0.06711056f + v * 0.00583715f);
            return Frac(52.9829189f * inner);
        }

        static float Frac(float value) => value - MathF.Floor(value);
    }
}
