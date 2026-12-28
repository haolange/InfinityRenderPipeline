using System.Numerics;

namespace InfinityTech.Rendering.GlobalIllumination
{
    // Sums weighted samples of RGB radiance into the zero and first order; Resolve divides by the total weight.
    public struct SphericalAccumulator
    {
        private Vector3 m_ZeroOrder;
        private Vector3 m_FirstOrderRed, m_FirstOrderGreen, m_FirstOrderBlue;

        public void Add(Vector3 radiance, Vector3 direction, float weight)
        {
            m_ZeroOrder += weight * radiance;
            m_FirstOrderRed += weight * radiance.X * direction;
            m_FirstOrderGreen += weight * radiance.Y * direction;
            m_FirstOrderBlue += weight * radiance.Z * direction;
        }

        public ProbeCoefficients Resolve(float totalWeight)
        {
            float scale = 1.0f / totalWeight;
            return new ProbeCoefficients
            {
                zeroOrder = m_ZeroOrder * scale,
                firstOrderRed = m_FirstOrderRed * scale,
                firstOrderGreen = m_FirstOrderGreen * scale,
                firstOrderBlue = m_FirstOrderBlue * scale,
            };
        }
    }
}
