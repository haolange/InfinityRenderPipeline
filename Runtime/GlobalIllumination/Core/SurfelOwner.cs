namespace InfinityTech.Rendering.GlobalIllumination
{
    /// <summary>
    /// The identity of a renderer's submesh as a resident surfel's owner and a ray tracing instance's record name it: 24 bits
    /// computed from the renderer's entity ID, so the instance and the surfels of every volume that cooked the renderer agree
    /// without a shared table. A lookup compares owners among the surfels within two spacings of a hit, where a collision is
    /// one in sixteen million.
    /// </summary>
    public static class SurfelOwner
    {
        // An unknown renderer: such an instance finds no cooked surfel; such a surfel, whose renderer the volume cannot reference
        // (another scene's), stands in for an instance that finds none of its own.
        public const uint None = 0xFFFFFFu;

        public static uint Of(ulong rendererId, int submesh)
        {
            if (rendererId == 0ul)
            {
                return None;
            }
            // The Murmur3 64-bit finalizer.
            ulong hash = unchecked(rendererId ^ (uint)submesh * 0x9E3779B97F4A7C15ul);
            hash = unchecked((hash ^ hash >> 33) * 0xFF51AFD7ED558CCDul);
            hash = unchecked((hash ^ hash >> 33) * 0xC4CEB9FE1A85EC53ul);
            return (uint)((hash ^ hash >> 33) % None);
        }
    }
}
