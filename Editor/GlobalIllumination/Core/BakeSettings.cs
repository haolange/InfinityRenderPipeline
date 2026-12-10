namespace InfinityTech.Rendering.GlobalIllumination.Editor
{
    // The per-bake choices beyond the profile.
    public struct BakeSettings
    {
        public EGlobalIlluminationProfile profile;
        // Transport rays end here (meters); farther surfaces count as sky.
        public float transportDistance;
        public int skyTransferRayCount;
        public int validityRayCount;
        public int depthRaysPerTexel;
        // Visibility rays per surfel and light: area-like lights (size > 0) and punctual ones.
        public int areaVisibilityRays;
        public int punctualVisibilityRays;
        public int maxReflectionCaptures;

        public static BakeSettings Default(EGlobalIlluminationProfile profile) => new BakeSettings
        {
            profile = profile,
            transportDistance = 128.0f,
            skyTransferRayCount = 256,
            validityRayCount = 64,
            depthRaysPerTexel = 16,
            areaVisibilityRays = 16,
            punctualVisibilityRays = 4,
            maxReflectionCaptures = 32,
        };
    }
}
