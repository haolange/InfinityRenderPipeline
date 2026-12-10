using System;
using System.Numerics;
using NUnit.Framework;

namespace InfinityTech.Rendering.GlobalIllumination.Tests
{
    public class PackedRadianceTests
    {
        [Test]
        public void RoundTrip_StaysWithinHalfAStep()
        {
            var random = new Random(7);
            for (int i = 0; i < 20000; ++i)
            {
                // 1e-4 .. 6e4: the normal and subnormal range below the largest finite value.
                float value = (float)Math.Pow(10.0, random.NextDouble() * 8.7 - 4.0);
                float red = PackedRadiance.Quantize(value, 6);
                float blue = PackedRadiance.Quantize(value, 5);
                // A normal value keeps 6 (5) mantissa bits: relative error at most 2^-7 (2^-6).
                if (value >= 6.2e-5f)
                {
                    Assert.LessOrEqual(Math.Abs(red - value) / value, 1.0f / 128.0f + 1e-6f, $"red {value}");
                    Assert.LessOrEqual(Math.Abs(blue - value) / value, 1.0f / 64.0f + 1e-6f, $"blue {value}");
                }
            }
        }

        [Test]
        public void ExactValues_RoundTripExactly_AndPackInTheirChannels()
        {
            var value = new Vector3(1.0f, 0.5f, 2.0f);
            uint packed = PackedRadiance.Encode(value);
            Assert.AreEqual(value, PackedRadiance.Decode(packed));
            Assert.AreEqual(15u << 6, packed & 0x7FFu, "Red 1.0: exponent 15, mantissa 0.");
            Assert.AreEqual(14u << 6, (packed >> 11) & 0x7FFu, "Green 0.5.");
            Assert.AreEqual(16u << 5, packed >> 22, "Blue 2.0.");
        }

        [Test]
        public void NegativeAndNaN_StoreZero_AndLargeValuesClamp()
        {
            Assert.AreEqual(Vector3.Zero, PackedRadiance.Quantize(new Vector3(-1.0f, float.NaN, -0.0f)));
            Vector3 clamped = PackedRadiance.Quantize(new Vector3(1e9f, float.PositiveInfinity, 1e9f));
            Assert.AreEqual(PackedRadiance.MaxRedGreen, clamped.X);
            Assert.AreEqual(PackedRadiance.MaxRedGreen, clamped.Y);
            Assert.AreEqual(PackedRadiance.MaxBlue, clamped.Z);
        }

        [Test]
        public void Rounding_IsToNearestEven()
        {
            // 1 + 1/128 lies halfway between 1 and 1 + 1/64 in 6 mantissa bits: ties go to the even mantissa (1.0).
            Assert.AreEqual(1.0f, PackedRadiance.Quantize(1.0f + 1.0f / 128.0f, 6));
            // 1 + 3/128 lies halfway between 1 + 1/64 (odd) and 1 + 2/64 (even).
            Assert.AreEqual(1.0f + 2.0f / 64.0f, PackedRadiance.Quantize(1.0f + 3.0f / 128.0f, 6));
            Assert.AreEqual(1.0f + 1.0f / 64.0f, PackedRadiance.Quantize(1.0f + 1.1f / 64.0f, 6));
        }

        [Test]
        public void Subnormals_AreKept()
        {
            float smallest = (float)Math.Pow(2.0, -20);
            Assert.AreEqual(smallest, PackedRadiance.Quantize(smallest, 6));
            Assert.AreEqual(0.0f, PackedRadiance.Quantize(smallest * 0.4f, 6), "Below half the smallest subnormal stores 0.");
        }

        // A recurrent store that multiplies by an albedo of at most 0.95 always moves the stored value: the largest relative
        // half step of either mantissa is below 5 %.
        [Test]
        public void ClampedAlbedo_AlwaysChangesTheStoredValue()
        {
            float value = 1000.0f;
            for (int i = 0; i < 300 && value > 1e-3f; ++i)
            {
                float next = PackedRadiance.Quantize(value * 0.95f, 5);
                Assert.Less(next, value, $"iteration {i}: {value}");
                value = next;
            }
        }
    }
}
