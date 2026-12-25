using System;
using System.Numerics;

namespace InfinityTech.Rendering.GlobalIllumination
{
    /// <summary>
    /// The probe radiance basis. Zero order L0 = (1/4pi) integral L; first order L1 = (1/4pi) integral L w (a three-vector per
    /// color channel), so radiance L(w) ~ L0 + 3 L1.w and irradiance over pi E(n)/pi = L0 + 2 L1.n. The optional second order
    /// stores a_m = (1/4pi) integral L p_m with p = {2xy, 2yz, (3z^2 - 1)/2, 2xz, x^2 - y^2}; it adds
    /// 3.75 (a0 p0 + a1 p1 + a3 p3 + a4 p4) + 5 a2 p2 to radiance and a quarter of that to irradiance over pi.
    /// Estimates from N directions of equal solid angle average their samples.
    /// </summary>
    public static class SphericalBasis
    {
        public const int SecondOrderCount = 5;

        public static void SecondOrderBasis(Vector3 w, Span<float> p)
        {
            p[0] = 2.0f * w.X * w.Y;
            p[1] = 2.0f * w.Y * w.Z;
            p[2] = 0.5f * (3.0f * w.Z * w.Z - 1.0f);
            p[3] = 2.0f * w.X * w.Z;
            p[4] = w.X * w.X - w.Y * w.Y;
        }

        // Radiance coefficient weights of the second order (projection over the basis' squared norm, times 4pi).
        private static float SecondOrderWeight(int m) => m == 2 ? 5.0f : 3.75f;

        // E(n)/pi of one channel from its first-order coefficients.
        public static float IrradianceOverPi(float zeroOrder, Vector3 firstOrder, Vector3 normal)
            => zeroOrder + 2.0f * Vector3.Dot(firstOrder, normal);

        // E(n)/pi of one channel including the second order.
        public static float IrradianceOverPi(float zeroOrder, Vector3 firstOrder, ReadOnlySpan<float> secondOrder, Vector3 normal)
        {
            Span<float> p = stackalloc float[SecondOrderCount];
            SecondOrderBasis(normal, p);
            float second = 0.0f;
            for (int m = 0; m < SecondOrderCount; ++m)
            {
                second += SecondOrderWeight(m) * secondOrder[m] * p[m];
            }
            return zeroOrder + 2.0f * Vector3.Dot(firstOrder, normal) + 0.25f * second;
        }

        // Radiance along w of one channel from its first-order coefficients.
        public static float Radiance(float zeroOrder, Vector3 firstOrder, Vector3 w) => zeroOrder + 3.0f * Vector3.Dot(firstOrder, w);
    }
}
