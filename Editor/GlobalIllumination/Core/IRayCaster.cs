using System.Numerics;

namespace InfinityTech.Rendering.GlobalIllumination.Editor
{
    // Closest-hit and any-hit queries against the bake scene's casters. The CPU BVH and the Editor's Unified Ray Tracing
    // adapter answer them alike.
    public interface IRayCaster
    {
        bool TraceClosest(Vector3 origin, Vector3 direction, float maxDistance, out RayHit hit);
        bool TraceAny(Vector3 origin, Vector3 direction, float maxDistance);
    }

    public struct RayHit
    {
        public float distance;
        public int triangle;
        // True when the ray hit the front face (or a double-sided surface).
        public bool frontFace;
        public Vector3 position;
        // The geometric normal facing the ray's origin side for a front-face hit.
        public Vector3 normal;
        public uint owner;
    }
}
