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
        [TestCase((1 << 20) - 1, 31, 63)]
        [TestCase(0, 31, 0)]
        [TestCase((1 << 20) - 1, 0, 63)]
        [TestCase(12345, 7, 21)]
        public void SourceReference_RoundTripsFields(int index, int dependency, int generation)
        {
            uint reference = ProbeSourceReference.Surfel(index, dependency, generation);
            Assert.IsTrue(ProbeSourceReference.IsSurfel(reference));
            Assert.AreEqual(index, ProbeSourceReference.SurfelIndex(reference));
            Assert.AreEqual(dependency, ProbeSourceReference.Dependency(reference));
            Assert.AreEqual(generation, ProbeSourceReference.Generation(reference));
        }

        [Test]
        public void SourceReference_GenerationWrapsAt64()
        {
            uint reference = ProbeSourceReference.Surfel(5, 3, 64);
            Assert.AreEqual(0, ProbeSourceReference.Generation(reference));
            Assert.AreEqual(5, ProbeSourceReference.SurfelIndex(reference));
            Assert.AreEqual(3, ProbeSourceReference.Dependency(reference));
            Assert.AreEqual(1, ProbeSourceReference.Generation(ProbeSourceReference.Surfel(5, 3, 65)));
        }

        [Test]
        public void SourceReference_TwoArgumentOverload_UsesGenerationZero()
        {
            Assert.AreEqual(ProbeSourceReference.Surfel(9, 2, 0), ProbeSourceReference.Surfel(9, 2));
        }

        [Test]
        public void SourceReference_SkyAndAbsorb_AreNotSurfels()
        {
            Assert.IsFalse(ProbeSourceReference.IsSurfel(ProbeSourceReference.Sky));
            Assert.IsFalse(ProbeSourceReference.IsSurfel(ProbeSourceReference.Absorb));
        }

        [Test]
        public void SourceReference_LargestSurfel_IsSurfelAndDistinctFromSentinels()
        {
            uint largest = ProbeSourceReference.Surfel((1 << 20) - 1, 31, 63);
            Assert.IsTrue(ProbeSourceReference.IsSurfel(largest));
            Assert.AreNotEqual(ProbeSourceReference.Sky, largest);
            Assert.AreNotEqual(ProbeSourceReference.Absorb, largest);
            Assert.AreEqual(0x7FFFFFFFu, largest);
        }

        [Test]
        public void SourceReference_OutOfRange_Throws()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => ProbeSourceReference.Surfel(1 << 20, 0, 0));
            Assert.Throws<ArgumentOutOfRangeException>(() => ProbeSourceReference.Surfel(-1, 0, 0));
            Assert.Throws<ArgumentOutOfRangeException>(() => ProbeSourceReference.Surfel(0, 32, 0));
        }

        [Test]
        public void LinearMoments_InterpolateToAverageOfProbeIrradiance()
        {
            ProbeCoefficients a = Uniform(10.0f, 5.0f);
            ProbeCoefficients b = Uniform(1.0f, -0.5f);
            Vector3 normal = Vector3.UnitX;

            Vector3 blended = ProbeInterpolation.Lerp(a, b, 0.5f).EvaluateIrradianceOverPi(normal);
            Vector3 average = 0.5f * (a.EvaluateIrradianceOverPi(normal) + b.EvaluateIrradianceOverPi(normal));

            // A: 10 + 2 * 5 = 20, B: 1 - 1 = 0, average 10.
            Assert.AreEqual(10.0f, average.X, 1e-5f);
            Assert.AreEqual(average.X, blended.X, 1e-5f);
            Assert.AreEqual(average.Y, blended.Y, 1e-5f);
            Assert.AreEqual(average.Z, blended.Z, 1e-5f);
        }

        [Test]
        public void RatioInterpolation_DoesNotMatchTrueAverage()
        {
            ProbeCoefficients a = Uniform(10.0f, 5.0f);
            ProbeCoefficients b = Uniform(1.0f, -0.5f);
            Vector3 normal = Vector3.UnitX;

            // The old representation stored L0 and the ratio L1 / L0 and interpolated both separately.
            float zeroOrder = 0.5f * (a.zeroOrder.X + b.zeroOrder.X);
            float ratio = 0.5f * (a.firstOrderRed.X / a.zeroOrder.X + b.firstOrderRed.X / b.zeroOrder.X);
            float ratioIrradiance = SphericalBasis.IrradianceOverPi(zeroOrder, new Vector3(ratio * zeroOrder, 0.0f, 0.0f), normal);

            float trueAverage = 0.5f * (a.EvaluateIrradianceOverPi(normal).X + b.EvaluateIrradianceOverPi(normal).X);

            // Ratios are 0.5 and -0.5, so the interpolated ratio is 0 and the lobe vanishes: 5.5 against the true 10.
            Assert.AreEqual(5.5f, ratioIrradiance, 1e-5f);
            Assert.AreEqual(10.0f, trueAverage, 1e-5f);
            Assert.Greater(MathF.Abs(trueAverage - ratioIrradiance), 1.0f);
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
