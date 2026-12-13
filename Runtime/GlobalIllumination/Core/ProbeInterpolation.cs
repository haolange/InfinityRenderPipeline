using System;
using System.Numerics;

namespace InfinityTech.Rendering.GlobalIllumination
{
    /// <summary>One corner of a Boundary cell as the receiver sees it.</summary>
    public struct ProbeCorner
    {
        public ProbeCoefficients coefficients;
        // Trilinear weight of the corner at the receiver.
        public float trilinear;
        public bool valid;
        // The corner probe's depth moments toward the receiver (mean and mean square of distance / (2 sqrt3 spacing)).
        public float depthMean, depthMeanSquare;
        // Receiver to corner distance (meters) and the cosine between that direction and the receiver normal.
        public float distance, facing;
    }

    /// <summary>
    /// The CPU reference of the receivers' Boundary cell blend (GlobalIlluminationSampling.hlsl): the corners' radiance
    /// moments weighted by trilinear weight, validity, the Chebyshev bound of each corner's depth moments at the receiver's
    /// distance and normal facing. Moments are linear in radiance, so the blend is the moments of the blended radiance. A
    /// cell whose every weight is zero yields zero moments: no corner may be seen from the receiver.
    /// </summary>
    public static class ProbeInterpolation
    {
        public const float VarianceFloor = 2e-4f;

        public static float ChebyshevVisibility(float mean, float meanSquare, float distance, float spacing)
        {
            float range = 2.0f * MathF.Sqrt(3.0f) * spacing;
            float d = MathF.Max(distance - 0.25f * spacing, 0.0f) / range;
            if (d <= mean)
            {
                return 1.0f;
            }
            float variance = MathF.Max(meanSquare - mean * mean, VarianceFloor);
            float excess = d - mean;
            float bound = variance / (variance + excess * excess);
            return bound * bound * bound;
        }

        public static ProbeCoefficients BlendBoundary(ReadOnlySpan<ProbeCorner> corners, float spacing)
        {
            var sum = new ProbeCoefficients();
            float total = 0.0f;
            foreach (ProbeCorner corner in corners)
            {
                float weight = corner.trilinear * (corner.valid ? 1.0f : 0.0f)
                    * ChebyshevVisibility(corner.depthMean, corner.depthMeanSquare, corner.distance, spacing)
                    * Math.Clamp(corner.facing + 0.2f, 0.0f, 1.0f);
                sum.zeroOrder += weight * corner.coefficients.zeroOrder;
                sum.firstOrderRed += weight * corner.coefficients.firstOrderRed;
                sum.firstOrderGreen += weight * corner.coefficients.firstOrderGreen;
                sum.firstOrderBlue += weight * corner.coefficients.firstOrderBlue;
                total += weight;
            }
            float inverse = total > 1e-5f ? 1.0f / total : 0.0f;
            sum.zeroOrder *= inverse;
            sum.firstOrderRed *= inverse;
            sum.firstOrderGreen *= inverse;
            sum.firstOrderBlue *= inverse;
            return sum;
        }

        /// <summary>The trilinear blend of two probes' moments (a Fast cell's hardware filter along one axis).</summary>
        public static ProbeCoefficients Lerp(in ProbeCoefficients a, in ProbeCoefficients b, float t) => new ProbeCoefficients
        {
            zeroOrder = Vector3.Lerp(a.zeroOrder, b.zeroOrder, t),
            firstOrderRed = Vector3.Lerp(a.firstOrderRed, b.firstOrderRed, t),
            firstOrderGreen = Vector3.Lerp(a.firstOrderGreen, b.firstOrderGreen, t),
            firstOrderBlue = Vector3.Lerp(a.firstOrderBlue, b.firstOrderBlue, t),
        };
    }
}
