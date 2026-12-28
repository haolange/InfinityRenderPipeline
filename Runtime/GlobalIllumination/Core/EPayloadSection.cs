namespace InfinityTech.Rendering.GlobalIllumination
{
    // The sections of a cooked global illumination payload (PayloadFormat). Every per-page array is contiguous per page in
    // page order; PayloadPage holds each page's ranges.
    public enum EPayloadSection
    {
        Pages = 1,
        // uint per finest-brick index cell; brick slots are page-local brick indices.
        Index = 2,
        // PayloadBrick per brick.
        Bricks = 3,
        // ProbeSourceRecord, sourcesPerProbe per probe.
        ProbeSources = 4,
        // uint (RGBA8 SNorm: virtual offset / spacing, validity) per probe.
        ProbeStatic = 5,
        // ushort per texel, 16 per probe (a 4x4 octahedral map in row order): low byte the mean, high byte the mean square of
        // the hit distance over 2 sqrt3 spacing (R8G8 UNorm), the two moments a receiver's Chebyshev test reads.
        ProbeDepth = 6,
        // SurfelRecord per surfel (payload probe references).
        Surfels = 7,
        // SurfelCaptureRecord per surfel: what the material capture evaluates.
        SurfelCaptures = 8,
        // uint (SurfelGrid range) per finest-brick index cell.
        SurfelCellRanges = 9,
        // PayloadVisibilityRun per cooked run.
        VisibilityRuns = 10,
        // byte (R8 UNorm visibility) per surfel per cooked run.
        VisibilityValues = 11,
        // uint (PageAddress.Pack) per dependency.
        Dependencies = 12,
        // ProbeSeamRecord per seam probe (payload brick indices and probe texels).
        Seams = 13,
        // ReflectionCaptureRecord per capture.
        ReflectionCaptures = 14,
        // ReflectionBinding per capture texel (6 faces x resolution^2).
        ReflectionBindings = 15,
        // ulong (LightVisibilityHash) per cooked light, in the asset's cooked light order.
        CookedLightHashes = 16,
        // uint (RGBA8, sRGB-encoded albedo clamped to 0.95) per surfel: the cooked initial value of SurfelAlbedo.
        SurfelAlbedo = 18,
        // uint (PackedRadiance) per surfel: the cooked initial value of SurfelEmissive.
        SurfelEmission = 19,
        // SurfelClusterRecord per surfel, then per cluster of the page.
        SurfelClusters = 20,
        // CellWallRecord per brick cell (64 per brick).
        CellWalls = 21,
    }
}
