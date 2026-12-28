using System;
using System.Numerics;

namespace InfinityTech.Rendering.GlobalIllumination
{
    /// <summary>
    /// Maps a transport ray's hit to the surfel that relights it. Surfels of a page are sorted by the page's finest-brick index
    /// cell (edge 4 s0), and a cell range is first (bits 0-19) and count (bits 20-31). The candidates are the surfels of the hit
    /// cell and of the neighbours within half a cell of the hit on each axis (the search radius is 2 surfel spacings = half a
    /// cell), facing the ray (n.(-d) > 0), within 2 spacings and belonging to the hit's capture owner. The closest one on a
    /// surface turned the hit's way wins, before any on another side of the same object: near an edge the nearest surfel may lie
    /// around it. No candidate absorbs the ray.
    /// </summary>
    public static class SurfelGrid
    {
        public const int NoSurfel = -1;
        // The cosine between a surfel's and the hit's normal above which they count as one side.
        private const float MinAlignment = 0.1f;

        public static uint CellRange(int first, int count)
        {
            if ((uint)first >= ProbeSourceReference.MaxSurfelsPerPage || (uint)count > 4095)
            {
                throw new ArgumentOutOfRangeException(nameof(count));
            }
            return (uint)first | ((uint)count << 20);
        }

        public static int RangeFirst(uint range) => (int)(range & 0xFFFFFu);
        public static int RangeCount(uint range) => (int)(range >> 20);

        // hitLocal: the hit in page-local meters, hitNormal its surface's normal on the ray's side; surfels: the page's surfels in cell order.
        public static int Select(Vector3 hitLocal, Vector3 hitNormal, Vector3 rayDirection, uint hitSurfelOwner, ReadOnlySpan<uint> cellRanges,
            ReadOnlySpan<SurfelPoint> surfels, float surfelSpacing, float cellSize, int resolution)
        {
            float maxDistance = 2.0f * surfelSpacing;
            float maxDistanceSquared = maxDistance * maxDistance;
            Vector3 cellPosition = hitLocal / cellSize;
            int cx = (int)MathF.Floor(cellPosition.X), cy = (int)MathF.Floor(cellPosition.Y), cz = (int)MathF.Floor(cellPosition.Z);
            int NeighbourStep(float position, int cell)
            {
                float fraction = position - cell;
                float reach = maxDistance / cellSize;
                return fraction < reach ? -1 : fraction > 1.0f - reach ? 1 : 0;
            }
            int sx = NeighbourStep(cellPosition.X, cx), sy = NeighbourStep(cellPosition.Y, cy), sz = NeighbourStep(cellPosition.Z, cz);

            int best = NoSurfel;
            float bestScore = float.MaxValue;
            for (int dz = 0; dz <= (sz != 0 ? 1 : 0); ++dz)
            for (int dy = 0; dy <= (sy != 0 ? 1 : 0); ++dy)
            for (int dx = 0; dx <= (sx != 0 ? 1 : 0); ++dx)
            {
                int x = cx + dx * sx, y = cy + dy * sy, z = cz + dz * sz;
                if ((uint)x >= (uint)resolution || (uint)y >= (uint)resolution || (uint)z >= (uint)resolution)
                {
                    continue;
                }
                uint range = cellRanges[BrickLayout.IndexOf(x, y, z, resolution)];
                int first = RangeFirst(range), end = first + RangeCount(range);
                for (int i = first; i < end; ++i)
                {
                    SurfelPoint surfel = surfels[i];
                    if (surfel.owner != hitSurfelOwner || Vector3.Dot(surfel.normal, -rayDirection) <= 0.0f)
                    {
                        continue;
                    }
                    float distanceSquared = Vector3.DistanceSquared(surfel.position, hitLocal);
                    if (distanceSquared > maxDistanceSquared)
                    {
                        continue;
                    }
                    float score = distanceSquared + (Vector3.Dot(surfel.normal, hitNormal) > MinAlignment ? 0.0f : maxDistanceSquared);
                    if (score < bestScore)
                    {
                        bestScore = score;
                        best = i;
                    }
                }
            }
            return best;
        }
    }
}
