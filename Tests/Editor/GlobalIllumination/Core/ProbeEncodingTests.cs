using System;
using System.Numerics;
using NUnit.Framework;
using InfinityTech.Rendering.GlobalIllumination.Editor;

namespace InfinityTech.Rendering.GlobalIllumination.Tests
{
    public class ProbeEncodingTests
    {
        private static ProbeCoefficients Uniform(float zeroOrder, float firstOrderX) => new ProbeCoefficients
        {
            zeroOrder = new Vector3(zeroOrder),
            firstOrderRed = new Vector3(firstOrderX, 0.0f, 0.0f),
            firstOrderGreen = new Vector3(firstOrderX, 0.0f, 0.0f),
            firstOrderBlue = new Vector3(firstOrderX, 0.0f, 0.0f),
        };

        [TestCase(0.0f)]
        [TestCase(1.0f)]
        [TestCase(-2.5f)]
        [TestCase(65504.0f)]
        [TestCase(-65504.0f)]
        public void Half_ExactValues_RoundTripUnchanged(float value)
        {
            Assert.AreEqual(value, ProbeCoefficientEncoding.Quantize(value));
        }

        [Test]
        public void Half_TieRoundsToEven()
        {
            // 1 + 2^-11 is halfway between 1 (even mantissa 0) and 1 + 2^-10 (odd): rounds down.
            Assert.AreEqual(1.0f, ProbeCoefficientEncoding.Quantize(1.0f + MathF.Pow(2.0f, -11)));
            // 1 + 3 * 2^-11 is halfway between 1 + 2^-10 (odd) and 1 + 2^-9 (even): rounds up.
            Assert.AreEqual(1.0f + MathF.Pow(2.0f, -9), ProbeCoefficientEncoding.Quantize(1.0f + 3.0f * MathF.Pow(2.0f, -11)));
            // Just above the tie rounds up, just below rounds down.
            Assert.AreEqual(1.0f + MathF.Pow(2.0f, -10), ProbeCoefficientEncoding.Quantize(1.0f + 1.5f * MathF.Pow(2.0f, -11)));
            Assert.AreEqual(1.0f, ProbeCoefficientEncoding.Quantize(1.0f + 0.5f * MathF.Pow(2.0f, -11)));
        }

        [Test]
        public void Half_Subnormals_RoundToUnitOf2PowMinus24()
        {
            float unit = MathF.Pow(2.0f, -24);
            Assert.AreEqual(MathF.Pow(2.0f, -20), ProbeCoefficientEncoding.Quantize(MathF.Pow(2.0f, -20)));
            Assert.AreEqual(unit, ProbeCoefficientEncoding.Quantize(unit));
            // Half a unit ties to even (zero); one and a half units ties to two units.
            Assert.AreEqual(0.0f, ProbeCoefficientEncoding.Quantize(0.5f * unit));
            Assert.AreEqual(2.0f * unit, ProbeCoefficientEncoding.Quantize(1.5f * unit));
            Assert.AreEqual(unit, ProbeCoefficientEncoding.Quantize(1.25f * unit));
            Assert.AreEqual(0.0f, ProbeCoefficientEncoding.Quantize(0.25f * unit));
            Assert.AreEqual(-2.0f * unit, ProbeCoefficientEncoding.Quantize(-1.5f * unit));
        }

        [Test]
        public void Half_BeyondMaximum_ClampsToFiniteMaximum()
        {
            Assert.AreEqual(65504.0f, ProbeCoefficientEncoding.Quantize(70000.0f));
            Assert.AreEqual(-65504.0f, ProbeCoefficientEncoding.Quantize(-70000.0f));
            Assert.AreEqual(65504.0f, ProbeCoefficientEncoding.Quantize(float.PositiveInfinity));
            Assert.AreEqual(-65504.0f, ProbeCoefficientEncoding.Quantize(float.NegativeInfinity));
            Assert.AreEqual(65504.0f, ProbeCoefficientEncoding.Quantize(65520.0f));
        }

        [Test]
        public void Half_NaN_EncodesToZero()
        {
            Assert.AreEqual((ushort)0, ProbeCoefficientEncoding.EncodeHalf(float.NaN));
            Assert.AreEqual(0.0f, ProbeCoefficientEncoding.Quantize(float.NaN));
        }

        [Test]
        public void Half_RelativeError_StaysWithinHalfUlp()
        {
            float worst = 0.0f;
            for (float value = 1e-3f; value <= 6e4f; value *= 1.0137f)
            {
                float quantized = ProbeCoefficientEncoding.Quantize(value);
                worst = MathF.Max(worst, MathF.Abs(quantized - value) / value);
            }
            Assert.LessOrEqual(worst, MathF.Pow(2.0f, -11));
            // The sweep must actually quantize something, or the bound is vacuous.
            Assert.Greater(worst, 1e-5f);
        }

        [Test]
        public void Half_Quantize_AppliesToEveryCoefficient()
        {
            float inexact = 1.0f + MathF.Pow(2.0f, -11);
            var source = new ProbeCoefficients
            {
                zeroOrder = new Vector3(inexact, 70000.0f, float.NaN),
                firstOrderRed = new Vector3(inexact, 0.0f, 0.0f),
                firstOrderGreen = new Vector3(0.0f, inexact, 0.0f),
                firstOrderBlue = new Vector3(0.0f, 0.0f, -70000.0f),
            };
            ProbeCoefficients result = ProbeCoefficientEncoding.Quantize(source);
            Assert.AreEqual(new Vector3(1.0f, 65504.0f, 0.0f), result.zeroOrder);
            Assert.AreEqual(new Vector3(1.0f, 0.0f, 0.0f), result.firstOrderRed);
            Assert.AreEqual(new Vector3(0.0f, 1.0f, 0.0f), result.firstOrderGreen);
            Assert.AreEqual(new Vector3(0.0f, 0.0f, -65504.0f), result.firstOrderBlue);
        }

        [TestCase(0, 0, 0)]
        [TestCase((1 << 20) - 1, 31, 15)]
        [TestCase(0, 31, 1)]
        [TestCase((1 << 20) - 1, 0, 0)]
        [TestCase(12345, 7, 8)]
        public void SourceReference_CookedSurfelRoundTripsFields(int index, int dependency, int skyParts)
        {
            uint reference = ProbeSourceReference.WithSky(ProbeSourceReference.Surfel(index, dependency), skyParts);
            Assert.IsTrue(ProbeSourceReference.IsSurfel(reference));
            Assert.IsFalse(ProbeSourceReference.IsRuntimeSurfel(reference));
            Assert.AreEqual(index, ProbeSourceReference.SurfelIndex(reference));
            Assert.AreEqual(dependency, ProbeSourceReference.Dependency(reference));
            Assert.AreEqual(skyParts, ProbeSourceReference.SkyParts(reference));
            Assert.AreEqual(0, ProbeSourceReference.EmissiveParts(reference));
        }

        [TestCase(0, 1, 0, 1)]
        [TestCase((1 << 12) - 1, 63, 31, 16)]
        [TestCase(77, 42, 5, 9)]
        public void SourceReference_EmissiveRuntimeSurfelRoundTripsFields(int slot, int generation, int dependency, int parts)
        {
            uint reference = ProbeSourceReference.WithEmissive(ProbeSourceReference.RuntimeSurfel(slot, generation, dependency), parts);
            Assert.IsTrue(ProbeSourceReference.IsSurfel(reference));
            Assert.IsTrue(ProbeSourceReference.IsRuntimeSurfel(reference));
            Assert.AreEqual(slot, ProbeSourceReference.RuntimeSlot(reference));
            Assert.AreEqual(generation, ProbeSourceReference.Generation(reference));
            Assert.AreEqual(dependency, ProbeSourceReference.Dependency(reference));
            Assert.AreEqual(parts, ProbeSourceReference.EmissiveParts(reference));
            Assert.AreEqual(0, ProbeSourceReference.SkyParts(reference));
        }

        [Test]
        public void SourceReference_ReplacesTheDependencyAndKeepsTheOtherFields()
        {
            uint reference = ProbeSourceReference.WithSky(ProbeSourceReference.Surfel(4711, 3), 9);
            Assert.AreEqual(ProbeSourceReference.WithSky(ProbeSourceReference.Surfel(4711, 30), 9), ProbeSourceReference.WithDependency(reference, 30));
        }

        [Test]
        public void SourceReference_SkyAndAbsorb_AreNotSurfels()
        {
            Assert.IsFalse(ProbeSourceReference.IsSurfel(ProbeSourceReference.Sky));
            Assert.AreEqual(ProbeSourceReference.PartCount, ProbeSourceReference.SkyParts(ProbeSourceReference.Sky));
            uint partlyOpen = ProbeSourceReference.WithSky(ProbeSourceReference.Absorb, 15);
            Assert.IsFalse(ProbeSourceReference.IsSurfel(partlyOpen));
            Assert.AreEqual(15, ProbeSourceReference.SkyParts(partlyOpen));
            Assert.AreEqual(0, ProbeSourceReference.SkyParts(ProbeSourceReference.Absorb));
            Assert.AreEqual(0, ProbeSourceReference.EmissiveParts(ProbeSourceReference.Absorb));
        }

        // The GPU masks the slot to its field, so the largest profile's slots must fit it.
        [Test]
        public void SourceReference_HoldsEveryProfilesRuntimeSlots()
        {
            foreach (EGlobalIlluminationProfile profile in Enum.GetValues(typeof(EGlobalIlluminationProfile)))
            {
                Assert.LessOrEqual(GlobalIlluminationProfile.Create(profile).runtimeSurfelsPerPage, ProbeSourceReference.MaxRuntimeSlots, profile.ToString());
            }
        }

        [Test]
        public void SourceReference_OutOfRange_Throws()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => ProbeSourceReference.Surfel(1 << 20, 0));
            Assert.Throws<ArgumentOutOfRangeException>(() => ProbeSourceReference.Surfel(-1, 0));
            Assert.Throws<ArgumentOutOfRangeException>(() => ProbeSourceReference.Surfel(0, 32));
            Assert.Throws<ArgumentOutOfRangeException>(() => ProbeSourceReference.WithSky(0u, 16), "A direction all sky is Sky.");
            Assert.Throws<ArgumentOutOfRangeException>(() => ProbeSourceReference.WithEmissive(0u, 0));
            Assert.Throws<ArgumentOutOfRangeException>(() => ProbeSourceReference.WithEmissive(0u, 17));
            Assert.Throws<ArgumentOutOfRangeException>(() => ProbeSourceReference.RuntimeSurfel(1 << 12, 1, 0));
            Assert.Throws<ArgumentOutOfRangeException>(() => ProbeSourceReference.RuntimeSurfel(0, 64, 0));
        }

        // Filtering two probes' moments gives the moments of the average radiance, whatever the evaluation does with them.
        [Test]
        public void LinearMoments_InterpolateToTheMomentsOfTheAverageRadiance()
        {
            var a = new SphericalAccumulator();
            var b = new SphericalAccumulator();
            var average = new SphericalAccumulator();
            const int Count = 256;
            for (int i = 0; i < Count; ++i)
            {
                Vector3 w = ProbeDirections.Fibonacci(i, Count);
                float left = 10.0f * MathF.Max(0.0f, w.X), right = MathF.Max(0.0f, -w.X) + 0.3f * w.Y * w.Y;
                a.Add(new Vector3(left), w, 1.0f);
                b.Add(new Vector3(right), w, 1.0f);
                average.Add(new Vector3(0.5f * (left + right)), w, 1.0f);
            }
            ProbeCoefficients blended = ProbeInterpolation.Lerp(a.Resolve(Count), b.Resolve(Count), 0.5f);
            ProbeCoefficients expected = average.Resolve(Count);
            Assert.AreEqual(expected.zeroOrder.X, blended.zeroOrder.X, 1e-5f);
            Assert.Less(Vector3.Distance(expected.firstOrderRed, blended.firstOrderRed), 1e-5f);
        }

        // Storing L1 / L0 and filtering both separately loses the brighter probe's lobe.
        [Test]
        public void RatioInterpolation_LosesTheBrighterProbesDirection()
        {
            ProbeCoefficients a = Uniform(10.0f, 5.0f);
            ProbeCoefficients b = Uniform(1.0f, -0.5f);
            float ratio = 0.5f * (a.firstOrderRed.X / a.zeroOrder.X + b.firstOrderRed.X / b.zeroOrder.X);
            Assert.AreEqual(0.0f, ratio * 0.5f * (a.zeroOrder.X + b.zeroOrder.X), 1e-5f, "Ratios 0.5 and -0.5 cancel.");
            Assert.AreEqual(2.25f, ProbeInterpolation.Lerp(a, b, 0.5f).firstOrderRed.X, 1e-5f);
        }

        [Test]
        public void DepthMoments_PackLowMeanHighMeanSquare()
        {
            Assert.AreEqual((ushort)0, ProbeStaticBake.PackDepthMoments(0.0f, 0.0f));
            Assert.AreEqual((ushort)0xFFFF, ProbeStaticBake.PackDepthMoments(1.0f, 1.0f));

            ushort packed = ProbeStaticBake.PackDepthMoments(0.5f, 0.25f);
            Assert.AreEqual(128, packed & 0xFF);
            Assert.AreEqual(64, packed >> 8);
        }

        [Test]
        public void DepthMoments_ClampsOutOfRangeInput()
        {
            Assert.AreEqual((ushort)0, ProbeStaticBake.PackDepthMoments(-1.0f, -3.0f));
            Assert.AreEqual((ushort)0xFFFF, ProbeStaticBake.PackDepthMoments(2.0f, 100.0f));
            ushort mixed = ProbeStaticBake.PackDepthMoments(5.0f, 0.0f);
            Assert.AreEqual(255, mixed & 0xFF);
            Assert.AreEqual(0, mixed >> 8);
        }
    }
}
