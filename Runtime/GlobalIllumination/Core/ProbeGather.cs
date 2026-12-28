using System.Numerics;

namespace InfinityTech.Rendering.GlobalIllumination
{
    /// <summary>
    /// The CPU reference of the ProbeGather kernel: a probe's moments from its N gather sources, each a direction of equal solid
    /// angle. A source fills its direction with its surfel and its sky part. An emissive source fills only the part it covers;
    /// what all of them leave open takes the average of the other sources. A probe whose every direction meets an emissive
    /// surface gathers those alone.
    /// </summary>
    public struct ProbeGather
    {
        private SphericalAccumulator m_Emissive, m_Other;
        private float m_Open;
        private int m_OtherCount, m_Count;

        /// <param name="surfel">The outgoing radiance of the source's surfel, zero when it has none.</param>
        /// <param name="sky">The sky's radiance along the direction; read only when the source has a sky part.</param>
        public void Add(uint source, Vector3 surfel, Vector3 sky, Vector3 direction)
        {
            const float Part = 1.0f / ProbeSourceReference.PartCount;
            int emissiveParts = ProbeSourceReference.EmissiveParts(source);
            if (emissiveParts > 0)
            {
                m_Emissive.Add(surfel, direction, emissiveParts * Part);
                m_Open += 1.0f - emissiveParts * Part;
            }
            else
            {
                float skyPart = ProbeSourceReference.SkyParts(source) * Part;
                m_Other.Add((1.0f - skyPart) * surfel + skyPart * sky, direction, 1.0f);
                m_OtherCount++;
            }
            m_Count++;
        }

        public ProbeCoefficients Resolve()
        {
            SphericalAccumulator sum = m_Emissive;
            sum.Add(m_Other, m_OtherCount > 0 ? 1.0f + m_Open / m_OtherCount : 0.0f);
            return sum.Resolve(m_Count);
        }
    }
}
