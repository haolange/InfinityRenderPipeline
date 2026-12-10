using System;

namespace InfinityTech.Rendering.GlobalIllumination
{
    /// <summary>
    /// The counts and spacings of one cook profile: finest probe spacing, probe gather direction count, surfel spacing,
    /// brick pool atlas and resident page capacities. Every value derives from the profile; nothing else selects them.
    /// </summary>
    public readonly struct GlobalIlluminationProfile
    {
        public readonly EGlobalIlluminationProfile profile;
        // Finest probe spacing (meters): level k spaces probes s0 * 2^k apart.
        public readonly float finestSpacing;
        // Probe gather directions (ProbeSources per probe).
        public readonly int gatherDirectionCount;
        // Surfel generation voxel edge (meters).
        public readonly float surfelSpacing;
        // Brick pool atlas in bricks per axis (x, y, z); each brick is 5 texels per axis.
        public readonly int atlasBricksX, atlasBricksY, atlasBricksZ;
        // Resident pages that shade, and resident pages whose surfels relight (transport).
        public readonly int shadingPageCapacity, transportPageCapacity;
        // Reflection capture face resolution.
        public readonly int reflectionResolution;
        public readonly int atlasBrickCount;
        // Edge of a finest brick (4 cells, meters) and the index resolution of a page (finest bricks per page axis).
        public readonly float finestBrickSize;
        public readonly int indexResolution;
        // Levels 0..levelCount-1; the coarsest brick spans one page.
        public readonly int levelCount;

        GlobalIlluminationProfile(EGlobalIlluminationProfile profile, float finestSpacing, int gatherDirectionCount, float surfelSpacing,
            int atlasBricksX, int atlasBricksY, int atlasBricksZ, int shadingPageCapacity, int transportPageCapacity, int reflectionResolution)
        {
            this.profile = profile;
            this.finestSpacing = finestSpacing;
            this.gatherDirectionCount = gatherDirectionCount;
            this.surfelSpacing = surfelSpacing;
            this.atlasBricksX = atlasBricksX;
            this.atlasBricksY = atlasBricksY;
            this.atlasBricksZ = atlasBricksZ;
            this.shadingPageCapacity = shadingPageCapacity;
            this.transportPageCapacity = transportPageCapacity;
            this.reflectionResolution = reflectionResolution;
            atlasBrickCount = atlasBricksX * atlasBricksY * atlasBricksZ;
            finestBrickSize = 4.0f * finestSpacing;
            indexResolution = (int)(PageAddress.PageSize / finestBrickSize);
            levelCount = BrickLayout.LevelCount(indexResolution);
        }

        public static GlobalIlluminationProfile Create(EGlobalIlluminationProfile profile) => profile switch
        {
            EGlobalIlluminationProfile.Mobile => new GlobalIlluminationProfile(profile, 1.0f, 64, 1.0f, 16, 16, 16, 16, 32, 32),
            EGlobalIlluminationProfile.Standard => new GlobalIlluminationProfile(profile, 0.5f, 128, 0.5f, 32, 32, 16, 48, 96, 64),
            EGlobalIlluminationProfile.High => new GlobalIlluminationProfile(profile, 0.25f, 256, 0.25f, 64, 64, 16, 128, 256, 128),
            _ => throw new ArgumentOutOfRangeException(nameof(profile), profile, "Unknown global illumination profile."),
        };
    }
}
