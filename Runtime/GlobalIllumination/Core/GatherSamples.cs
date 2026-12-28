using System;
using System.Numerics;

namespace InfinityTech.Rendering.GlobalIllumination
{
    /// <summary>
    /// The rays a probe's gather sources are traced with, and what each names. RaysPerSource x N Fibonacci directions cover the
    /// sphere evenly, turned by the probe's lattice rotation. A ray names the surfel its hit reads or, the farther the hit, the
    /// cluster around that surfel about as large as the solid angle one source stands for; open sky names one of a few fixed
    /// directions. <see cref="ProbeSourceMerge"/> then makes one source of all rays that name the same thing. The bake and
    /// GlobalIlluminationTransport.urtshader trace these rays by these rules.
    /// </summary>
    public static class GatherSamples
    {
        public const int RaysPerSource = 16;
        // The sky is smooth (two spherical harmonic bands): its rays gather into this many directions.
        public const int SkyDirectionCount = 16;
        // Clusters of level k = 1 .. span 2^k surfel spacings.
        public const int ClusterLevelCount = 3;
        // Coprime to the ray counts: consecutive rays are far apart, so what a full ProbeSourceMerge drops is spread evenly.
        private const int RayStride = 397;

        public static int RayCount(int sourceCount) => sourceCount * RaysPerSource;

        /// <summary>Entry i of the tracing order: an index among the rayCount (a power of two) Fibonacci directions.</summary>
        public static int Ray(int i, int rayCount) => (i * RayStride) & (rayCount - 1);

        /// <summary>
        /// The hit distance beyond which a ray reads level 1 clusters; each further level begins at twice the distance. At a
        /// distance t a source's solid angle of 4 pi / N spans 4 t / sqrt N: a cluster is about that large.
        /// </summary>
        public static float ClusterDistance(float surfelSpacing, int sourceCount) => surfelSpacing * MathF.Sqrt(2.0f * sourceCount) / 4.5f;

        /// <summary>The largest cluster level a ray that hit at the distance may read, 0 for the surfel itself.</summary>
        public static int ClusterLevel(float distance, float clusterDistance)
            => distance <= clusterDistance ? 0 : distance <= 2.0f * clusterDistance ? 1 : distance <= 4.0f * clusterDistance ? 2 : ClusterLevelCount;

        /// <summary>The sky direction (of SkyDirectionCount Fibonacci directions) nearest to an open ray.</summary>
        public static int SkyDirection(Vector3 direction)
        {
            int nearest = 0;
            float best = float.MinValue;
            for (int i = 0; i < SkyDirectionCount; ++i)
            {
                float alignment = Vector3.Dot(direction, ProbeDirections.Fibonacci(i, SkyDirectionCount));
                if (alignment > best)
                {
                    best = alignment;
                    nearest = i;
                }
            }
            return nearest;
        }
    }
}
