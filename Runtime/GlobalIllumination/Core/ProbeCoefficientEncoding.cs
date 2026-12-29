using System;
using System.Numerics;

namespace InfinityTech.Rendering.GlobalIllumination
{
    /// <summary>
    /// The stored form of a probe's radiance moments: one R16G16B16A16_SFloat texel per color channel holding (L0, L1x, L1y,
    /// L1z) of that channel (R19: signed radiance moments). The coefficients are linear in radiance, so hardware trilinear
    /// filtering, the seam fix-up and visibility-weighted blends all interpolate the true moments. Encoding rounds each value
    /// to the nearest half (ties to even), clamps to the largest finite half and maps NaN to 0, as the GPU store does.
    /// </summary>
    public static class ProbeCoefficientEncoding
    {
        public const float MaxHalf = 65504.0f;

        public static ProbeCoefficients Quantize(in ProbeCoefficients coefficients)
        {
            return new ProbeCoefficients
            {
                zeroOrder = Quantize(coefficients.zeroOrder),
                firstOrderRed = Quantize(coefficients.firstOrderRed),
                firstOrderGreen = Quantize(coefficients.firstOrderGreen),
                firstOrderBlue = Quantize(coefficients.firstOrderBlue),
            };
        }

        public static Vector3 Quantize(Vector3 value) => new Vector3(Quantize(value.X), Quantize(value.Y), Quantize(value.Z));

        public static float Quantize(float value) => DecodeHalf(EncodeHalf(value));

        public static ushort EncodeHalf(float value)
        {
            if (float.IsNaN(value))
            {
                return 0;
            }
            uint bits = (uint)BitConverter.SingleToInt32Bits(Math.Clamp(value, -MaxHalf, MaxHalf));
            uint sign = (bits >> 16) & 0x8000u;
            int exponent = (int)((bits >> 23) & 0xFFu) - 127 + 15;
            uint mantissa = bits & 0x7FFFFFu;
            if (exponent <= 0)
            {
                // Subnormal half (or zero): shift the implicit one in and round to nearest even.
                if (exponent < -10)
                {
                    return (ushort)sign;
                }
                mantissa |= 0x800000u;
                int shift = 14 - exponent;
                uint halfMantissa = mantissa >> shift;
                uint remainder = mantissa & ((1u << shift) - 1u);
                uint halfway = 1u << (shift - 1);
                if (remainder > halfway || (remainder == halfway && (halfMantissa & 1u) != 0u))
                {
                    halfMantissa++;
                }
                return (ushort)(sign | halfMantissa);
            }
            uint result = ((uint)exponent << 10) | (mantissa >> 13);
            uint rest = mantissa & 0x1FFFu;
            if (rest > 0x1000u || (rest == 0x1000u && (result & 1u) != 0u))
            {
                // A carry into the exponent is the correct rounding; the clamp above keeps it finite.
                result++;
            }
            return (ushort)(sign | result);
        }

        public static float DecodeHalf(ushort half)
        {
            int sign = (half & 0x8000) != 0 ? -1 : 1;
            int exponent = (half >> 10) & 0x1F;
            int mantissa = half & 0x3FF;
            if (exponent == 0)
            {
                return sign * mantissa * (1.0f / (1 << 24));
            }
            if (exponent == 31)
            {
                return mantissa == 0 ? sign * float.PositiveInfinity : float.NaN;
            }
            return sign * (1.0f + mantissa / 1024.0f) * MathF.Pow(2.0f, exponent - 15);
        }
    }
}
