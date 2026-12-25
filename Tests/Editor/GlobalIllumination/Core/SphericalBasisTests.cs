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
                accumulator.Add(new Vector3(radiance(w)), w);
            }
            return accumulator.Resolve();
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

        // A clamped-cosine radiance lobe max(0, w.z): exact E(n)/pi = 1/4 + n.z/3 at band 1 (L0 = 1/4, L1 = z/6).
        [Test]
        public void CosineLobe_IrradianceWithinOnePercent()
        {
            ProbeCoefficients coefficients = Project(w => Math.Max(0.0f, w.Z), 256);
            Assert.AreEqual(0.25f, coefficients.zeroOrder.X, 0.0025f);
            Assert.AreEqual(1.0f / 6.0f, coefficients.firstOrderRed.Z, 0.0017f);
            Vector3 up = Vector3.UnitZ;
            Assert.AreEqual(0.25f + 1.0f / 3.0f, coefficients.EvaluateIrradianceOverPi(up).X, 0.01f * (0.25f + 1.0f / 3.0f));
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
