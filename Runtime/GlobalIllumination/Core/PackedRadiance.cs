using System;
using System.Numerics;

namespace InfinityTech.Rendering.GlobalIllumination
{
    /// <summary>
    /// The B10G11R11 unsigned float of every stored radiance and irradiance (R19): red and green carry 6 mantissa bits, blue
    /// 5, all a 5-bit exponent with bias 15, red in bits 0-10, green in 11-21, blue in 22-31. Encoding rounds to the nearest
    /// value (ties to even), maps NaN and negatives to 0 and clamps to the largest finite value; HDR values are not dithered.
    /// The GPU's store and this encoder agree, so the CPU reference solver and sampler quantize like the GPU.
    /// </summary>
    public static class PackedRadiance
    {
        public const float MaxRedGreen = 65024.0f;
        public const float MaxBlue = 64512.0f;

        public static uint Encode(Vector3 value)
        {
            return EncodeChannel(value.X, 6) | (EncodeChannel(value.Y, 6) << 11) | (EncodeChannel(value.Z, 5) << 22);
        }

        public static Vector3 Decode(uint packed)
        {
            return new Vector3(DecodeChannel(packed & 0x7FFu, 6), DecodeChannel((packed >> 11) & 0x7FFu, 6), DecodeChannel(packed >> 22, 5));
        }

        // The value the format stores for a channel of red or green (6 mantissa bits) or blue (5).
        public static float Quantize(float value, int mantissaBits) => DecodeChannel(EncodeChannel(value, mantissaBits), mantissaBits);

        public static Vector3 Quantize(Vector3 value) => Decode(Encode(value));

        internal static uint EncodeChannel(float value, int mantissaBits)
        {
            uint maxBits = (30u << mantissaBits) | ((1u << mantissaBits) - 1u);
            if (!(value > 0.0f))
            {
                return 0u;
            }
            if (float.IsInfinity(value) || value >= DecodeChannel(maxBits, mantissaBits))
            {
                return maxBits;
            }
            int bits = BitConverter.SingleToInt32Bits(value);
            int exponent = ((bits >> 23) & 0xFF) - 127 + 15;
            uint mantissa = (uint)bits & 0x7FFFFFu;
            if (exponent <= 0)
            {
                // Subnormal: value = m * 2^(-14 - mantissaBits).
                double scaled = value * Math.Pow(2.0, 14 + mantissaBits);
                return (uint)Math.Round(scaled, MidpointRounding.ToEven);
            }
            int shift = 23 - mantissaBits;
            uint kept = mantissa >> shift;
            uint remainder = mantissa & ((1u << shift) - 1u);
            uint half = 1u << (shift - 1);
            if (remainder > half || (remainder == half && (kept & 1u) != 0u))
            {
                kept++;
                if (kept == 1u << mantissaBits)
                {
                    kept = 0u;
                    exponent++;
                }
            }
            if (exponent >= 31)
            {
                return maxBits;
            }
            return ((uint)exponent << mantissaBits) | kept;
        }

        internal static float DecodeChannel(uint bits, int mantissaBits)
        {
            uint exponent = bits >> mantissaBits;
            uint mantissa = bits & ((1u << mantissaBits) - 1u);
            if (exponent == 0u)
            {
                return (float)(mantissa * Math.Pow(2.0, -14 - mantissaBits));
            }
            return (float)((1.0 + mantissa / (double)(1u << mantissaBits)) * Math.Pow(2.0, (int)exponent - 15));
        }
    }
}
