using NUnit.Framework;

namespace InfinityTech.Rendering.GlobalIllumination.Tests
{
    public class LightVisibilityHashTests
    {
        private static ulong Hash(float x, float range, bool castShadows, uint cullingMask)
        {
            LightVisibilityHash hash = LightVisibilityHash.Start();
            hash.Add(x);
            hash.Add(range);
            hash.Add(castShadows);
            hash.Add(cullingMask);
            return hash.value;
        }

        [Test]
        public void SameInputs_SameHash_AnyChange_NewHash()
        {
            ulong reference = Hash(1.0f, 10.0f, true, ~0u);
            Assert.AreEqual(reference, Hash(1.0f, 10.0f, true, ~0u));
            Assert.AreNotEqual(reference, Hash(1.0001f, 10.0f, true, ~0u));
            Assert.AreNotEqual(reference, Hash(1.0f, 10.5f, true, ~0u));
            Assert.AreNotEqual(reference, Hash(1.0f, 10.0f, false, ~0u));
            Assert.AreNotEqual(reference, Hash(1.0f, 10.0f, true, 1u));
            Assert.AreNotEqual(LightVisibilityHash.Start().value, reference);
        }

        private static ulong QuantizedHash(float position, float direction)
        {
            LightVisibilityHash hash = LightVisibilityHash.Start();
            hash.AddQuantized(position, LightVisibilityHash.LengthStep);
            hash.AddQuantized(direction, LightVisibilityHash.DirectionStep);
            return hash.value;
        }

        // The baker and the runtime derive a pose through different paths: a last-bit difference keeps the hash, a real
        // move changes it.
        [Test]
        public void Quantized_IgnoresLastBitNoise_AndSeesAMove()
        {
            foreach (float position in new[] { 0.0f, 1.2345f, -17.5f, 1234.567f, 0.001f })
            {
                ulong reference = QuantizedHash(position, 0.70710678f);
                float next = System.BitConverter.Int32BitsToSingle(System.BitConverter.SingleToInt32Bits(position == 0.0f ? 1e-7f : position) + 1);
                Assert.AreEqual(reference, QuantizedHash(position == 0.0f ? 1e-7f : next, 0.70710678f), $"one ulp at {position}");
                Assert.AreEqual(reference, QuantizedHash(position, 0.70710684f), "one ulp of a direction");
                Assert.AreNotEqual(reference, QuantizedHash(position + 0.002f, 0.70710678f), $"2 mm at {position}");
                Assert.AreNotEqual(reference, QuantizedHash(position, 0.7075f), "0.03 degrees of a direction");
            }
            Assert.AreEqual(QuantizedHash(0.0f, 0.0f), QuantizedHash(-0.0f, -0.0f), "Negative zero is zero.");
        }
    }
}
