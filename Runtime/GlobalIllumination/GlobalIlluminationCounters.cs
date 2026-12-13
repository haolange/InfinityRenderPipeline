namespace InfinityTech.Rendering.GlobalIllumination
{
    /// <summary>
    /// What the global illumination module did not do this frame and why: every weight-0 visibility state, held-back
    /// residency and rejected content is counted here, never substituted (the debug display reads it).
    /// </summary>
    public struct GlobalIlluminationCounters
    {
        public int shadingPages;
        public int transportPages;
        public int pagesWaitingDependencies;
        public int pagesMissingDependencies;
        public int residencyAllocationFailures;
        // Pages near the viewers that stay out or stay transport-only because a capacity is full (bricks, seams, surfels,
        // transport slots).
        public int pagesOverBudget;
        public int visibilityRunsValid;
        public int visibilityRunsUnproduced;
        public int visibilityRunsStaleRefreshing;
        public int visibilityRunsStaleNoRefresh;
        public int visibilityRunsDropped;
        public int visibilityRunsOverPageLimit;
        // Runs a changed occluder made Stale this frame (it may shadow their light at their page).
        public int visibilityRunsRestaledByOccluders;
        // Reflection captures of shading pages holding a relight slot, published to the reflection atlas, and left without a
        // slot because every slot is taken.
        public int reflectionCapturesResident;
        public int reflectionCapturesPublished;
        public int reflectionCapturesOverSlots;
        // Pages synthesized around the viewers, and bricks the runtime transport producer traced this frame.
        public int synthesizedPages;
        public int transportBricksTraced;
        public int componentsWithoutAsset;
        public int componentsRejected;
        public int reseedCount;
    }
}
