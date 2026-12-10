using System.Numerics;

namespace InfinityTech.Rendering.GlobalIllumination
{
    // A surfel as the transport mapping sees it: page-local position, unit normal and surfel owner.
    public struct SurfelPoint
    {
        public Vector3 position;
        public Vector3 normal;
        public uint owner;
    }
}
