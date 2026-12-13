using System.Collections.Generic;
using System.Numerics;

namespace InfinityTech.Rendering.GlobalIllumination.Editor
{
    /// <summary>
    /// The baker's engine-free input: static caster triangles with their surface (diffuse reflectance, emission, owner) and
    /// per-vertex texture coordinate and color, the lights whose visibility is cooked, the sky radiance and the volume to cook.
    /// The Editor adapter fills it from the scene; tests build it in code.
    /// </summary>
    public sealed class BakeScene
    {
        public readonly List<Vector3> positions = new List<Vector3>();
        // Per position: the first texture coordinate and the RGBA8 vertex color the material capture evaluates.
        public readonly List<Vector2> uvs = new List<Vector2>();
        public readonly List<uint> colors = new List<uint>();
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

        public const uint White = 0xFFFFFFFFu;

        public void AddTriangle(Vector3 a, Vector3 b, Vector3 c, in BakeSurface surface)
            => AddTriangle(a, b, c, Vector2.Zero, Vector2.Zero, Vector2.Zero, White, White, White, surface);

        public void AddTriangle(Vector3 a, Vector3 b, Vector3 c, Vector2 uvA, Vector2 uvB, Vector2 uvC, uint colorA, uint colorB, uint colorC, in BakeSurface surface)
        {
            int first = positions.Count;
            positions.Add(a);
            positions.Add(b);
            positions.Add(c);
            uvs.Add(uvA);
            uvs.Add(uvB);
            uvs.Add(uvC);
            colors.Add(colorA);
            colors.Add(colorB);
            colors.Add(colorC);
            indices.Add(first);
            indices.Add(first + 1);
            indices.Add(first + 2);
            surfaces.Add(surface);
        }

        /// <summary>The bounds of every caster triangle (empty scene: the volume).</summary>
        public void ResolveCasterBounds(out Vector3 min, out Vector3 max)
        {
            if (positions.Count == 0)
            {
                min = volumeMin;
                max = volumeMax;
                return;
            }
            min = new Vector3(float.MaxValue);
            max = new Vector3(float.MinValue);
            foreach (Vector3 position in positions)
            {
                min = Vector3.Min(min, position);
                max = Vector3.Max(max, position);
            }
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
        // Diffuse reflectance (base color times one minus metallic) and emission of the material as a constant: the
        // ConstantMaterialEvaluator's value, which a material evaluator that reads textures replaces per surfel.
        public Vector3 albedo;
        public Vector3 emission;
        // The owner (one renderer's submesh, numbered from 1 by the adapter); surfels and ray tracing instances carry it.
        public uint owner;
        // A double-sided surface has front faces both ways (no absorbing back face).
        public bool doubleSided;
        // Occluder of light visibility: whether it casts shadows, and the layer and rendering layers a light's culling mask
        // and caster layers filter (RayTracingInstancePassesCasterFilter's rule).
        public bool castsShadow;
        public int layer;
        public uint renderingLayers;

        public bool Occludes(in BakeLight light) => castsShadow && (light.cullingMask & (1 << layer)) != 0 && (renderingLayers & light.casterLayers) != 0;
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
        // The light's culling mask and caster layers: which occluders it takes (BakeSurface.Occludes).
        public int cullingMask;
        public uint casterLayers;
        // The LightVisibilityHash the Editor computed; the payload stores it with the cooked runs.
        public ulong visibilityHash;
    }
}
