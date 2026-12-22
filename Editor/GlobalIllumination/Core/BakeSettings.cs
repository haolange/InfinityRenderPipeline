namespace InfinityTech.Rendering.GlobalIllumination.Editor
{
    // The per-bake choices beyond the profile.
    public struct BakeSettings
    {
        public EGlobalIlluminationProfile profile;
        // Transport rays end here (meters); a farther surface absorbs, open sky beyond it is sky.
        public float transportDistance;
        public int skyTransferRayCount;
        public int validityRayCount;
        public int depthRaysPerTexel;
        // Visibility rays per surfel and area-like light (a disc, a rectangle or a sun with an angular radius); a light with one
        // direction per surfel takes one ray.
        public int areaVisibilityRays;
        public int maxReflectionCaptures;

        public static BakeSettings Default(EGlobalIlluminationProfile profile) => new BakeSettings
        {
            profile = profile,
            transportDistance = 32.0f,
            skyTransferRayCount = 256,
            validityRayCount = 64,
            depthRaysPerTexel = 16,
            areaVisibilityRays = 16,
            maxReflectionCaptures = 32,
        };
    }
}
