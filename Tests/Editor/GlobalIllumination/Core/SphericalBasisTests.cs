using System;
using System.Numerics;
using NUnit.Framework;

namespace InfinityTech.Rendering.GlobalIllumination.Tests
{
    public class SphericalBasisTests
    {
        private static ProbeCoefficients Project(Func<Vector3, float> radiance, int count)
        {
            var accumulator = new SphericalAccumulator();
            for (int i = 0; i < count; ++i)
            {
                Vector3 w = ProbeDirections.Fibonacci(i, count);
                accumulator.Add(new Vector3(radiance(w)), w, 1.0f);
            }
            return accumulator.Resolve(count);
        }

        [Test]
        public void FibonacciDirections_AreUnit_AndBalanced()
        {
            foreach (int count in new[] { 64, 128, 256 })
            {
                Vector3 sum = Vector3.Zero;
                for (int i = 0; i < count; ++i)
                {
                    Vector3 w = ProbeDirections.Fibonacci(i, count);
                    Assert.AreEqual(1.0f, w.Length(), 1e-5f);
                    sum += w;
                }
                Assert.Less((sum / count).Length(), 0.02f, $"{count} directions average to nearly zero.");
            }
        }

        [Test]
        public void Rotations_KeepLengthsAndAreAllDifferent()
        {
            Vector3 w = Vector3.Normalize(new Vector3(0.3f, -0.5f, 0.81f));
            var seen = new System.Collections.Generic.List<Vector3>();
            for (int k = 0; k < ProbeDirections.RotationCount; ++k)
            {
                Vector3 r = ProbeDirections.Rotate(w, k);
                Assert.AreEqual(1.0f, r.Length(), 1e-5f);
                foreach (Vector3 other in seen)
                {
                    Assert.Greater(Vector3.Distance(r, other), 1e-3f);
                }
                seen.Add(r);
            }
        }

        [Test]
        public void LatticeRotation_IsStable_AndUsesEveryRotation()
        {
            Assert.AreEqual(ProbeDirections.RotationOf(3, -7, 11), ProbeDirections.RotationOf(3, -7, 11));
            var counts = new int[ProbeDirections.RotationCount];
            for (int z = 0; z < 16; ++z)
                for (int y = 0; y < 16; ++y)
                    for (int x = 0; x < 16; ++x)
                        counts[ProbeDirections.RotationOf(x - 8, y - 8, z - 8)]++;
            foreach (int count in counts)
            {
                Assert.Greater(count, 4096 / ProbeDirections.RotationCount / 2);
            }
        }

        [Test]
        public void ConstantRadiance_ProjectsToItsValue_WithZeroFirstOrder()
        {
            ProbeCoefficients coefficients = Project(_ => 2.5f, 128);
            Assert.AreEqual(2.5f, coefficients.zeroOrder.X, 1e-5f);
            Assert.Less(coefficients.firstOrderRed.Length(), 0.02f);
            Assert.AreEqual(2.5f, coefficients.EvaluateIrradianceOverPi(Vector3.UnitY).X, 0.05f, "E/pi of a uniform sky is its radiance.");
        }

        // A clamped-cosine radiance lobe max(0, w.z): L0 = 1/4, L1 = z/6, and E(z)/pi = 2/3 exactly. Two bands give 7/12 there and
        // -1/12 behind; the implied second order brings the lit side within 7 % and the dark side to a small positive value.
        [Test]
        public void CosineLobe_ImpliedSecondOrderHoldsBothSides()
        {
            ProbeCoefficients coefficients = Project(w => Math.Max(0.0f, w.Z), 256);
            Assert.AreEqual(0.25f, coefficients.zeroOrder.X, 0.0025f);
            Assert.AreEqual(1.0f / 6.0f, coefficients.firstOrderRed.Z, 0.0017f);
            Vector3 up = Vector3.UnitZ;
            Assert.AreEqual(2.0f / 3.0f, coefficients.EvaluateIrradianceOverPi(up).X, 0.07f * 2.0f / 3.0f);
            Assert.That(coefficients.EvaluateIrradianceOverPi(-up).X, Is.InRange(0.0f, 0.06f));
        }

        // A disc light of radiance 1 and half angle `angle` in surroundings of radiance `ambient`: the surface that faces away
        // receives half the ambient or more, and must not evaluate to black. Two bands clamp it to zero.
        [TestCase(25.0f, 0.02f)]
        [TestCase(45.0f, 0.02f)]
        [TestCase(45.0f, 0.05f)]
        [TestCase(60.0f, 0.05f)]
        public void StrongLight_LeavesTheSurfaceFacingAwayItsAmbient(float angle, float ambient)
        {
            float cosine = MathF.Cos(angle * MathF.PI / 180.0f);
            ProbeCoefficients coefficients = Project(w => w.Z >= cosine ? 1.0f : ambient, 4096);
            Assert.Greater(coefficients.firstOrderRed.Length(), 0.5f * coefficients.zeroOrder.X, "The case needs an L1 that two bands turn negative.");
            float error = 0.0f;
            for (int degrees = 0; degrees <= 180; degrees += 15)
            {
                float radians = degrees * MathF.PI / 180.0f;
                var normal = new Vector3(MathF.Sin(radians), 0.0f, MathF.Cos(radians));
                float exact = 0.0f;
                for (int i = 0; i < 4096; ++i)
                {
                    Vector3 w = ProbeDirections.Fibonacci(i, 4096);
                    exact += (w.Z >= cosine ? 1.0f : ambient) * MathF.Max(0.0f, Vector3.Dot(w, normal)) * 4.0f / 4096.0f;
                }
                float actual = coefficients.EvaluateIrradianceOverPi(normal).X;
                Assert.Greater(actual, 0.0f, $"{degrees} degrees from the light");
                error = MathF.Max(error, MathF.Abs(actual - exact));
            }
            Assert.Less(error, 0.25f * coefficients.zeroOrder.X);
        }

        // The second order of a z-zonal radiance 3z^2 - 1 projects onto p2 only: a2 = (1/4pi) int (3z^2 - 1)(3z^2 - 1)/2 = 2/5.
        [Test]
        public void SecondOrder_ProjectsAndReconstructsAZonalFunction()
        {
            int count = 1024;
            Span<float> p = stackalloc float[SphericalBasis.SecondOrderCount];
            var a = new float[SphericalBasis.SecondOrderCount];
            for (int i = 0; i < count; ++i)
            {
                Vector3 w = ProbeDirections.Fibonacci(i, count);
                float radiance = 3 * w.Z * w.Z - 1;
                SphericalBasis.SecondOrderBasis(w, p);
                for (int m = 0; m < a.Length; ++m) a[m] += radiance * p[m] / count;
            }
            Assert.AreEqual(0.4f, a[2], 0.01f);
            for (int m = 0; m < a.Length; ++m)
            {
                if (m != 2) Assert.AreEqual(0.0f, a[m], 0.01f);
            }
            // Irradiance over pi of 3z^2 - 1 at the pole: A2/pi = 1/4 times the radiance's band-2 value 2: 0.5.
            Assert.AreEqual(0.5f, SphericalBasis.IrradianceOverPi(0.0f, Vector3.Zero, a, Vector3.UnitZ), 0.02f);
        }
    }
}
