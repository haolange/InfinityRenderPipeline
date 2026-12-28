using System;
using System.Numerics;

namespace InfinityTech.Rendering.GlobalIllumination
{
    /// <summary>
    /// The rays a probe's gather sources are traced with. RaysPerDirection x N Fibonacci directions cover the sphere evenly,
    /// and each belongs to the nearest of the probe's N gather directions, so a direction stands for the solid angle around it.
    /// Its source (<see cref="ProbeSourceReference"/>) is the surfel that the nearest ray to meet one found, with the part of
    /// the rays that saw the sky; where rays met emissive surfaces, the first such surfel with the part they make up, whatever
    /// the others saw. A small window or lamp so counts with its own solid angle, instead of filling a direction or missing it.
    /// The bake and GlobalIlluminationTransport.urtshader trace by this one table and one rule (<see cref="Select"/>).
    /// </summary>
    public static class GatherSamples
    {
        public const int RaysPerDirection = 16;

        public static int RayCount(int directionCount) => directionCount * RaysPerDirection;

        /// <summary>
        /// One entry per ray, grouped by gather direction, the ray nearest to the direction first: bits 0-15 the ray's index
        /// among the RayCount Fibonacci directions, bits 16-31 its gather direction. The probe's rotation turns both alike, so
        /// one table serves every probe.
        /// </summary>
        public static uint[] CreateRayTable(int directionCount)
        {
            int rayCount = RayCount(directionCount);
            var table = new uint[rayCount];
            var keys = new (int direction, float alignment, int ray)[rayCount];
            for (int ray = 0; ray < rayCount; ++ray)
            {
                Vector3 w = ProbeDirections.Fibonacci(ray, rayCount);
                int nearest = 0;
                float best = float.MinValue;
                for (int i = 0; i < directionCount; ++i)
                {
                    float alignment = Vector3.Dot(w, ProbeDirections.Fibonacci(i, directionCount));
                    if (alignment > best)
                    {
                        best = alignment;
                        nearest = i;
                    }
                }
                keys[ray] = (nearest, best, ray);
            }
            Array.Sort(keys, (l, r) => l.direction != r.direction ? l.direction.CompareTo(r.direction)
                : l.alignment != r.alignment ? r.alignment.CompareTo(l.alignment) : l.ray.CompareTo(r.ray));
            for (int entry = 0; entry < rayCount; ++entry)
            {
                table[entry] = (uint)keys[entry].ray | (uint)keys[entry].direction << 16;
            }
            return table;
        }

        /// <summary>
        /// A direction's source from its rays: how many there were, how many saw the sky and how many met an emissive surface,
        /// and the first surfel found on an emissive and on any other surface, nearest to the direction first (absorbed when
        /// there is none).
        /// </summary>
        public static uint Select(int rayCount, int skyCount, int emissiveCount, uint emissiveSource, uint otherSource)
        {
            if (emissiveCount > 0 && ProbeSourceReference.IsSurfel(emissiveSource))
            {
                return ProbeSourceReference.WithEmissive(emissiveSource, Math.Max(Parts(emissiveCount, rayCount), 1));
            }
            return skyCount == rayCount ? ProbeSourceReference.Sky
                : ProbeSourceReference.WithSky(otherSource, Math.Min(Parts(skyCount, rayCount), ProbeSourceReference.PartCount - 1));
        }

        // count of rayCount in sixteenths, rounded.
        private static int Parts(int count, int rayCount) => (2 * ProbeSourceReference.PartCount * count + rayCount) / (2 * rayCount);

        public static int Ray(uint entry) => (int)(entry & 0xFFFFu);

        public static int Direction(uint entry) => (int)(entry >> 16);
    }
}
