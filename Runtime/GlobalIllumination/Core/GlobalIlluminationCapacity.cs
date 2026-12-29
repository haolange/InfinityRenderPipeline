using System;

namespace InfinityTech.Rendering.GlobalIllumination
{
    /// <summary>
    /// The resident capacities of the field for one residency directory: the profile's limits, lowered to what the directory
    /// can ever hold resident at once (the largest pages that fit the profile's page counts). The pools, the residency and the
    /// visibility runs are sized from it, so a small scene does not pay for a profile sized for dense interiors. The brick
    /// atlas keeps the profile's X and Y extent and lowers its Z layers.
    /// </summary>
    public readonly struct GlobalIlluminationCapacity : IEquatable<GlobalIlluminationCapacity>
    {
        // Relit reflection captures resident at once (each a 6-slice target and its texel bindings).
        public const int MaxResidentReflections = 32;

        public readonly int shadingPages, transportPages;
        public readonly int surfels, visibilityValues, seams;
        public readonly int atlasBricksX, atlasBricksY, atlasBricksZ;

        public int atlasBrickCount => atlasBricksX * atlasBricksY * atlasBricksZ;

        private GlobalIlluminationCapacity(int shadingPages, int transportPages, int surfels, int seams, int atlasBricksX, int atlasBricksY, int atlasBricksZ)
        {
            this.shadingPages = shadingPages;
            this.transportPages = transportPages;
            this.surfels = surfels;
            visibilityValues = 8 * surfels;
            this.seams = seams;
            this.atlasBricksX = atlasBricksX;
            this.atlasBricksY = atlasBricksY;
            this.atlasBricksZ = atlasBricksZ;
        }

        /// <summary>The profile's own limits (no directory lowers them).</summary>
        public static GlobalIlluminationCapacity Of(in GlobalIlluminationProfile profile) => new GlobalIlluminationCapacity(
            profile.shadingPageCapacity, profile.transportPageCapacity, profile.surfelCapacity, profile.seamCapacity,
            profile.atlasBricksX, profile.atlasBricksY, profile.atlasBricksZ);

        /// <summary>
        /// The limits for a directory: each one is the sum over the largest pages a residency could hold at once, rounded to
        /// its storage granule (a surfel state row, an atlas layer), and never above the profile's.
        /// </summary>
        public static GlobalIlluminationCapacity Of(in GlobalIlluminationProfile profile, ReadOnlySpan<ResidencyPage> pages)
        {
            int shadingPages = Math.Max(1, Math.Min(profile.shadingPageCapacity, pages.Length));
            int transportPages = Math.Max(1, Math.Min(profile.transportPageCapacity, pages.Length));
            // A directory rebuild is cold: one array serves the three sorts.
            var values = new int[pages.Length];

            for (int i = 0; i < pages.Length; ++i) values[i] = pages[i].poolSurfelCount;
            // Clamped before the rounding, so the sum can never wrap (the profile capacity is a whole number of rows).
            int surfels = Math.Min(SumLargest(values, transportPages), profile.surfelCapacity);
            surfels = RoundUp(Math.Max(surfels, 1), GlobalIlluminationProfile.SurfelStateWidth);

            for (int i = 0; i < pages.Length; ++i) values[i] = pages[i].brickCount;
            int bricks = Math.Max(1, SumLargest(values, shadingPages));
            int layer = profile.atlasBricksX * profile.atlasBricksY;
            int bricksZ = Math.Min(profile.atlasBricksZ, (bricks + layer - 1) / layer);

            for (int i = 0; i < pages.Length; ++i) values[i] = pages[i].seamCount;
            int seams = Math.Min(profile.seamCapacity, Math.Max(1, SumLargest(values, shadingPages)));

            return new GlobalIlluminationCapacity(shadingPages, transportPages, surfels, seams, profile.atlasBricksX, profile.atlasBricksY, bricksZ);
        }

        private static int SumLargest(int[] values, int count)
        {
            Array.Sort(values);
            long sum = 0;
            for (int i = values.Length - 1, taken = 0; i >= 0 && taken < count; --i, ++taken)
            {
                sum += values[i];
            }
            return (int)Math.Min(sum, int.MaxValue);
        }

        private static int RoundUp(int value, int granule) => (value + granule - 1) / granule * granule;

        public bool Equals(GlobalIlluminationCapacity other) => shadingPages == other.shadingPages && transportPages == other.transportPages
            && surfels == other.surfels && seams == other.seams && atlasBricksX == other.atlasBricksX && atlasBricksY == other.atlasBricksY
            && atlasBricksZ == other.atlasBricksZ;

        public override bool Equals(object obj) => obj is GlobalIlluminationCapacity other && Equals(other);

        public override int GetHashCode() => HashCode.Combine(shadingPages, transportPages, surfels, seams, atlasBricksZ);
    }
}
