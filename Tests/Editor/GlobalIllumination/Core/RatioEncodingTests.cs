using System;
using System.Numerics;
using NUnit.Framework;

namespace InfinityTech.Rendering.GlobalIllumination.Tests
{
    public class RatioEncodingTests
    {
        [Test]
        public void Zero_DecodesExactly_WithoutDither()
        {
            Assert.AreEqual(127, RatioEncoding.Encode(0.0f, 0.0f));
            Assert.AreEqual(0.0f, RatioEncoding.Decode(RatioEncoding.Encode(0.0f, 0.0f)));
            Assert.AreEqual(-1.0f, RatioEncoding.Decode(RatioEncoding.Encode(-1.0f, 0.3f)), 1e-6f, "The bottom code is not dithered.");
            Assert.AreEqual(1.0f, RatioEncoding.Decode(RatioEncoding.Encode(1.0f, 0.4f)), 1e-6f, "The top code stays 254.");
        }

        [Test]
        public void Codes_StayInZeroTo254_AndDecodeWithinOneStep()
        {
            for (int i = -100; i <= 100; ++i)
            {
                float ratio = i / 100.0f;
                foreach (float dither in new[] { -0.49f, 0.0f, 0.49f })
                {
                    byte code = RatioEncoding.Encode(ratio, dither);
                    Assert.LessOrEqual(code, 254);
                    Assert.AreEqual(ratio, RatioEncoding.Decode(code), 1.0f / 127.0f + 1e-6f);
                }
            }
        }

        [Test]
        public void DitheredAverage_IsUnbiased()
        {
            float ratio = 0.3141f;
            double sum = 0.0;
            int count = 0;
            for (int z = 0; z < 8; ++z)
                for (int y = 0; y < 32; ++y)
                    for (int x = 0; x < 32; ++x)
                    {
                        sum += RatioEncoding.Decode(RatioEncoding.Encode(ratio, RatioEncoding.DitherOffset(x, y, z)));
                        count++;
                    }
            Assert.AreEqual(ratio, sum / count, 0.5 / 127.0 * 0.2, "The spatial dither averages to the unquantized ratio.");
        }

        // Any non-negative radiance has |L1| <= L0, so the clamp never changes a physical estimate.
        [Test]
        public void NonNegativeRadiance_StaysInsideTheUnitRatio()
        {
            var random = new Random(3);
            for (int trial = 0; trial < 200; ++trial)
            {
                var accumulator = new SphericalAccumulator();
                int peak = random.Next(128);
                for (int i = 0; i < 128; ++i)
                {
                    float value = i == peak ? 100.0f : (float)random.NextDouble() * (trial % 2 == 0 ? 1.0f : 0.0f);
                    accumulator.Add(new Vector3(value), ProbeDirections.Fibonacci(i, 128));
                }
                ProbeCoefficients coefficients = accumulator.Resolve();
                Vector3 ratio = coefficients.firstOrderRed / coefficients.zeroOrder.X;
                Assert.LessOrEqual(ratio.Length(), 1.0f + 1e-5f);
                Vector3 encoded = RatioEncoding.Ratio(coefficients.firstOrderRed, coefficients.zeroOrder.X);
                Assert.Less(Vector3.Distance(ratio, encoded), 1e-5f, "Inside the bound the clamp is the identity.");
            }
            Assert.AreEqual(1.0f, RatioEncoding.Ratio(new Vector3(3, 0, 4), 1.0f).Length(), 1e-6f, "Noise beyond the bound is clamped to it.");
        }
    }
}
