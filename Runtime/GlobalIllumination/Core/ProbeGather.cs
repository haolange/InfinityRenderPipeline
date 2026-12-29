using System.Numerics;

namespace InfinityTech.Rendering.GlobalIllumination
{
    /// <summary>
    /// The CPU reference of the ProbeGather kernel: a probe's moments are the sum of its sources' radiance times the moments of
    /// the rays each stands for, over all rays of the probe. Rays that named nothing weigh as black.
    /// </summary>
    public struct ProbeGather
    {
        private SphericalAccumulator m_Sum;

        /// <param name="radiance">The outgoing radiance of the source's surface, or the sky's along its direction.</param>
        public void Add(in ProbeSourceRecord source, Vector3 radiance) => m_Sum.Add(radiance, source.MeanDirection(), source.RayCount());

        public ProbeCoefficients Resolve(int rayCount) => m_Sum.Resolve(rayCount);
    }
}
