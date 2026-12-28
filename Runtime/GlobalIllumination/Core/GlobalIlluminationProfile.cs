using System;

namespace InfinityTech.Rendering.GlobalIllumination
{
    /// <summary>
    /// The counts and spacings of one cook profile: finest probe spacing, gather sources per probe, surfel spacing,
    /// brick pool atlas and resident capacities. Every value derives from the profile; nothing else selects them.
    ///
    /// The gather sources dominate memory: probes x sources x 8 bytes. A dense interior page (two storeys of sixteen
    /// rooms) cooks 260 bricks at 1 m and 1604 at 0.5 m, so the atlas brick count is the source budget (32, 256 and
    /// 512 MiB) and the shading capacity stays a few pages around the cameras. A directory that needs less allocates less
    /// (GlobalIlluminationCapacity).
    /// </summary>
    public readonly struct GlobalIlluminationProfile
    {
        public readonly EGlobalIlluminationProfile profile;
        // Finest probe spacing (meters): level k spaces probes s0 * 2^k apart.
        public readonly float finestSpacing;
        // The length of a probe's gather source list, a power of two (GatherSamples traces 16 rays per entry).
        public readonly int sourcesPerProbe;
        // Surfel generation voxel edge (meters).
        public readonly float surfelSpacing;
        // Brick pool atlas in bricks per axis (x, y, z); each brick is 5 texels per axis.
        public readonly int atlasBricksX, atlasBricksY, atlasBricksZ;
        // Resident pages that shade, and resident pages whose surfels relight (transport): a shading page's own and
        // neighbour pages (one page of transport distance) must be transport resident.
        public readonly int shadingPageCapacity, transportPageCapacity;
        // Resident surfels (the surfel state textures hold SurfelStateWidth per row), light visibility values (R8) and seam
        // records.
        public readonly int surfelCapacity, visibilityValueCapacity, seamCapacity;
        // Reflection capture face resolution.
        public readonly int reflectionResolution;
        // Runtime surfel slots of every page when the runtime transport producer runs (ProbePageRecord.runtimeSurfelFirst on).
        public readonly int runtimeSurfelsPerPage;
        public readonly int atlasBrickCount;
        // Edge of a finest brick (4 cells, meters) and the index resolution of a page (finest bricks per page axis).
        public readonly float finestBrickSize;
        public readonly int indexResolution;
        // Levels 0..levelCount-1; the coarsest brick spans one page.
        public readonly int levelCount;

        // Width of the per-surfel state textures (SurfelIncoming, SurfelAlbedo, SurfelEmissive) and of the visibility cache.
        public const int SurfelStateWidth = 4096;

        private GlobalIlluminationProfile(EGlobalIlluminationProfile profile, float finestSpacing, int sourcesPerProbe, float surfelSpacing,
            int atlasBricksX, int atlasBricksY, int atlasBricksZ, int shadingPageCapacity, int transportPageCapacity, int surfelCapacity,
            int reflectionResolution, int runtimeSurfelsPerPage)
        {
            this.profile = profile;
            this.finestSpacing = finestSpacing;
            this.sourcesPerProbe = sourcesPerProbe;
            this.surfelSpacing = surfelSpacing;
            this.atlasBricksX = atlasBricksX;
            this.atlasBricksY = atlasBricksY;
            this.atlasBricksZ = atlasBricksZ;
            this.shadingPageCapacity = shadingPageCapacity;
            this.transportPageCapacity = transportPageCapacity;
            this.surfelCapacity = surfelCapacity;
            visibilityValueCapacity = 8 * surfelCapacity;
            seamCapacity = 32 * atlasBricksX * atlasBricksY * atlasBricksZ;
            this.reflectionResolution = reflectionResolution;
            this.runtimeSurfelsPerPage = runtimeSurfelsPerPage;
            atlasBrickCount = atlasBricksX * atlasBricksY * atlasBricksZ;
            finestBrickSize = 4.0f * finestSpacing;
            indexResolution = (int)(PageAddress.PageSize / finestBrickSize);
            levelCount = BrickLayout.LevelCount(indexResolution);
        }

        public static GlobalIlluminationProfile Create(EGlobalIlluminationProfile profile) => profile switch
        {
            EGlobalIlluminationProfile.Mobile => new GlobalIlluminationProfile(profile, 1.0f, 32, 1.0f, 16, 16, 4, 4, 48, 512 * 1024, 32, 1024),
            EGlobalIlluminationProfile.Standard => new GlobalIlluminationProfile(profile, 1.0f, 64, 1.0f, 32, 16, 8, 9, 80, 1024 * 1024, 64, 2048),
            EGlobalIlluminationProfile.High => new GlobalIlluminationProfile(profile, 0.5f, 64, 0.5f, 32, 32, 8, 27, 128, 4096 * 1024, 128, 4096),
            _ => throw new ArgumentOutOfRangeException(nameof(profile), profile, "Unknown global illumination profile."),
        };
    }
}
