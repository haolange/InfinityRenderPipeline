using UnityEngine;

namespace InfinityTech.Rendering.Reflection
{
    /// <summary>
    /// A reflection cube another module produces: a 6-slice array in CubemapFaceDirection layout without mips, holding linear
    /// radiance. The producer supplies a projection proxy and a concentric influence volume. A new content id is a new
    /// cube: the producer gave the array to other content.
    /// </summary>
    internal struct ReflectionCubeSource
    {
        public ulong contentId;
        public Texture cubeArray;
        public uint version;
        public Vector3 capturePosition;
        public Vector3 projectionExtents;
        public ReflectionInfluence influence;
    }
}
