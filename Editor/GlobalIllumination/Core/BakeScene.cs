using System.Collections.Generic;
using System.Numerics;

namespace InfinityTech.Rendering.GlobalIllumination.Editor
{
    /// <summary>
    /// The baker's engine-free input: static caster triangles with their surface (albedo, emission, owner), the lights whose
    /// visibility is cooked, the sky radiance and the volume to cook. The Editor adapter fills it from the scene; tests build
    /// it in code.
    /// </summary>
    public sealed class BakeScene
    {
        public readonly List<Vector3> positions = new List<Vector3>();
        // Three per triangle, counter-clockwise seen from the front face.
        public readonly List<int> indices = new List<int>();
        // One per triangle.
        public readonly List<BakeSurface> surfaces = new List<BakeSurface>();
        public readonly List<BakeLight> lights = new List<BakeLight>();
        // Uniform sky radiance per channel used by the reference solver; the runtime reads the sky SH instead.
        public Vector3 skyRadiance;
        public Vector3 volumeMin, volumeMax;

        public int triangleCount => surfaces.Count;

        public Vector3 TriangleNormal(int triangle)
        {
            Vector3 a = positions[indices[3 * triangle]];
            return Vector3.Normalize(Vector3.Cross(positions[indices[3 * triangle + 1]] - a, positions[indices[3 * triangle + 2]] - a));
        }

        public void AddTriangle(Vector3 a, Vector3 b, Vector3 c, in BakeSurface surface)
        {
            int first = positions.Count;
            positions.Add(a);
            positions.Add(b);
            positions.Add(c);
            indices.Add(first);
            indices.Add(first + 1);
            indices.Add(first + 2);
            surfaces.Add(surface);
        }

        // Two triangles of a quad a-b-c-d, counter-clockwise from the front.
        public void AddQuad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, in BakeSurface surface)
        {
            AddTriangle(a, b, c, surface);
            AddTriangle(a, c, d, surface);
        }
    }

    public struct BakeSurface
    {
        public Vector3 albedo;
        public Vector3 emission;
        // The owner index (an object of the scene); surfels and ray tracing instances carry it.
        public uint owner;
        // A double-sided surface has front faces both ways (no absorbing back face).
        public bool doubleSided;
    }

    public enum EBakeLightKind
    {
        Directional = 0,
        Point = 1,
    }

    public struct BakeLight
    {
        public EBakeLightKind kind;
        // Point: world position; Directional: the direction light travels.
        public Vector3 position;
        public Vector3 direction;
        // Radiance scale (E/pi at unit distance for a point light, E/pi for a directional one).
        public Vector3 intensity;
        public float range;
        // Angular radius (directional) or source radius (point) for soft visibility.
        public float size;
        public bool castShadows;
        // The LightVisibilityHash the Editor computed; the payload stores it with the cooked runs.
        public ulong visibilityHash;
    }
}
