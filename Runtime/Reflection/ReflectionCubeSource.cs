using UnityEngine;

namespace InfinityTech.Rendering.Reflection
{
    /// <summary>
    /// A reflection cube another module produces: a 6-slice array in CubemapFaceDirection layout without mips, holding linear
    /// radiance. The probe atlas filters it like a baked probe's cube when it enters a slot or its version changes. Its box is
    /// both its influence (with a fade band inside) and its projection proxy; it ranks below every authored probe (importance
    /// 0). A new content id is a new cube: the producer gave the array to other content.
    /// </summary>
    internal struct ReflectionCubeSource
    {
        public ulong contentId;
        public Texture cubeArray;
        public uint version;
        public Vector3 capturePosition;
        public Vector3 boxMin;
        public Vector3 boxMax;
    }
}
