using System.Numerics;

namespace InfinityTech.Rendering.GlobalIllumination
{
    // Sums equal-solid-angle samples of RGB radiance into the zero and first order; Resolve averages them.
    public struct SphericalAccumulator
    {
        private Vector3 m_ZeroOrder;
        private Vector3 m_FirstOrderRed, m_FirstOrderGreen, m_FirstOrderBlue;
        private int m_Count;

        public void Add(Vector3 radiance, Vector3 direction)
        {
            m_ZeroOrder += radiance;
            m_FirstOrderRed += radiance.X * direction;
            m_FirstOrderGreen += radiance.Y * direction;
            m_FirstOrderBlue += radiance.Z * direction;
            m_Count++;
        }

        public ProbeCoefficients Resolve()
        {
            float scale = m_Count > 0 ? 1.0f / m_Count : 0.0f;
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
