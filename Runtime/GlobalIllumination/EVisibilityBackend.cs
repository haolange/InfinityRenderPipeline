namespace InfinityTech.Rendering.GlobalIllumination
{
    /// <summary>
    /// The producer of the light visibility cache. Both write the same R8 cache through the same runs; neither adds a field,
    /// a branch in a semantic kernel or a cooked section.
    /// </summary>
    public enum EVisibilityBackend
    {
        // Ray when the ray tracing environment is ready on hardware, ShadowMap otherwise.
        Automatic = 0,
        // Shadow rays through the ray tracing environment; an error when the environment is not ready.
        Ray = 1,
        // A transient shadow map per refreshed light view and a resolve kernel.
        ShadowMap = 2,
    }
}
