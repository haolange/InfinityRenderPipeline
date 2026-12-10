using System;
using System.Collections.Generic;
using System.Numerics;

namespace InfinityTech.Rendering.GlobalIllumination.Editor
{
    /// <summary>
    /// One surfel per mutually visible piece of caster surface inside a (voxel of edge surfelSpacing, dominant normal octant)
    /// bin. The surface is sampled at a quarter of the spacing; samples gather into fragments (sub-voxel cell, triangle). A
    /// bin's fragments split into clusters by visibility from the largest remaining fragment, so the coplanar floors of two
    /// rooms that share a voxel across a thin wall stay two surfels. A surfel takes the area-weighted centroid projected on
    /// the triangle of the fragment nearest to it, the area-weighted normal, albedo and emission, the majority owner and the
    /// radius of a disc of its area.
    /// </summary>
    public static class SurfelGeneration
    {
        const int SubdivisionCount = 4;

        struct Fragment
        {
            public int subcell;
            public int triangle;
            public double area;
            public Vector3 centroidSum;
            public Vector3 Centroid() => centroidSum / (float)area;
        }

        public static List<BakeSurfel> Generate(BakeScene scene, IRayCaster caster, float surfelSpacing)
        {
            var bins = new Dictionary<(int, int, int, int), Dictionary<(int, int), Fragment>>();
            float sampleSpacing = surfelSpacing / SubdivisionCount;
            for (int triangle = 0; triangle < scene.triangleCount; ++triangle)
            {
                Vector3 a = scene.positions[scene.indices[3 * triangle]];
                Vector3 b = scene.positions[scene.indices[3 * triangle + 1]];
                Vector3 c = scene.positions[scene.indices[3 * triangle + 2]];
                Vector3 cross = Vector3.Cross(b - a, c - a);
                float area = cross.Length() * 0.5f;
                if (area <= 1e-12f)
                {
                    continue;
                }
                Vector3 normal = cross / (2.0f * area);
                int octant = (normal.X >= 0 ? 1 : 0) | (normal.Y >= 0 ? 2 : 0) | (normal.Z >= 0 ? 4 : 0);
                int steps = Math.Max(1, (int)MathF.Ceiling(MathF.Max((b - a).Length(), (c - a).Length()) / sampleSpacing));
                float sampleArea = area / (steps * steps);
                // Stratified barycentric samples: the centers of the steps x steps sub-triangles.
                for (int i = 0; i < steps; ++i)
                {
                    for (int j = 0; j < steps - i; ++j)
                    {
                        AddSample(bins, a + (b - a) * ((i + 1.0f / 3.0f) / steps) + (c - a) * ((j + 1.0f / 3.0f) / steps), octant, sampleArea, triangle, sampleSpacing);
                        if (j < steps - i - 1)
                        {
                            AddSample(bins, a + (b - a) * ((i + 2.0f / 3.0f) / steps) + (c - a) * ((j + 2.0f / 3.0f) / steps), octant, sampleArea, triangle, sampleSpacing);
                        }
                    }
                }
            }

            var surfels = new List<BakeSurfel>(bins.Count);
            var fragments = new List<Fragment>();
            var cluster = new List<Fragment>();
            foreach (Dictionary<(int, int), Fragment> bin in bins.Values)
            {
                fragments.Clear();
                fragments.AddRange(bin.Values);
                // Largest first, ties by (subcell, triangle): the clustering is reproducible.
                fragments.Sort((l, r) => l.area != r.area ? r.area.CompareTo(l.area) : l.subcell != r.subcell ? l.subcell.CompareTo(r.subcell) : l.triangle.CompareTo(r.triangle));
                while (fragments.Count > 0)
                {
                    cluster.Clear();
                    Fragment seed = fragments[0];
                    cluster.Add(seed);
                    fragments.RemoveAt(0);
                    for (int i = 0; i < fragments.Count; ++i)
                    {
                        if (Visible(scene, caster, seed, fragments[i]))
                        {
                            cluster.Add(fragments[i]);
                            fragments.RemoveAt(i--);
                        }
                    }
                    surfels.Add(BuildSurfel(scene, cluster));
                }
            }
            // A stable order (by position) keeps bakes reproducible.
            surfels.Sort((l, r) => l.position.X != r.position.X ? l.position.X.CompareTo(r.position.X)
                : l.position.Y != r.position.Y ? l.position.Y.CompareTo(r.position.Y) : l.position.Z.CompareTo(r.position.Z));
            return surfels;
        }

        static void AddSample(Dictionary<(int, int, int, int), Dictionary<(int, int), Fragment>> bins, Vector3 p, int octant, float area, int triangle, float sampleSpacing)
        {
            int sx = (int)MathF.Floor(p.X / sampleSpacing), sy = (int)MathF.Floor(p.Y / sampleSpacing), sz = (int)MathF.Floor(p.Z / sampleSpacing);
            int vx = FloorDivide(sx), vy = FloorDivide(sy), vz = FloorDivide(sz);
            var key = (vx, vy, vz, octant);
            if (!bins.TryGetValue(key, out Dictionary<(int, int), Fragment> bin))
            {
                bin = new Dictionary<(int, int), Fragment>();
                bins.Add(key, bin);
            }
            int subcell = (sx - vx * SubdivisionCount) + SubdivisionCount * ((sy - vy * SubdivisionCount) + SubdivisionCount * (sz - vz * SubdivisionCount));
            bin.TryGetValue((subcell, triangle), out Fragment fragment);
            fragment.subcell = subcell;
            fragment.triangle = triangle;
            fragment.area += area;
            fragment.centroidSum += p * area;
            bin[(subcell, triangle)] = fragment;
        }

        static int FloorDivide(int value) => value >= 0 ? value / SubdivisionCount : -((-value + SubdivisionCount - 1) / SubdivisionCount);

        // Both ends lift along their normals by a quarter of their distance: a convex surface of radius above half that
        // distance still sees itself, while a wall standing between the two pieces blocks the segment.
        static bool Visible(BakeScene scene, IRayCaster caster, in Fragment from, in Fragment to)
        {
            Vector3 p = from.Centroid(), q = to.Centroid();
            float distance = Vector3.Distance(p, q);
            if (distance < 1e-5f)
            {
                return true;
            }
            float lift = 0.25f * distance + 1e-4f;
            Vector3 origin = p + scene.TriangleNormal(from.triangle) * lift;
            Vector3 target = q + scene.TriangleNormal(to.triangle) * lift;
            Vector3 segment = target - origin;
            float length = segment.Length();
            return length < 1e-5f || !caster.TraceAny(origin, segment / length, length);
        }

        static BakeSurfel BuildSurfel(BakeScene scene, List<Fragment> cluster)
        {
            double area = 0.0;
            Vector3 centroid = Vector3.Zero, normal = Vector3.Zero, albedo = Vector3.Zero, emission = Vector3.Zero;
            var owners = new Dictionary<uint, double>();
            foreach (Fragment fragment in cluster)
            {
                float weight = (float)fragment.area;
                BakeSurface surface = scene.surfaces[fragment.triangle];
                area += fragment.area;
                centroid += fragment.centroidSum;
                normal += scene.TriangleNormal(fragment.triangle) * weight;
                albedo += surface.albedo * weight;
                emission += surface.emission * weight;
                owners.TryGetValue(surface.owner, out double ownerArea);
                owners[surface.owner] = ownerArea + fragment.area;
            }
            float totalArea = (float)area;
            centroid /= totalArea;
            int nearestTriangle = cluster[0].triangle;
            float nearestDistance = float.MaxValue;
            foreach (Fragment fragment in cluster)
            {
                float distance = Vector3.DistanceSquared(fragment.Centroid(), centroid);
                if (distance < nearestDistance)
                {
                    nearestDistance = distance;
                    nearestTriangle = fragment.triangle;
                }
            }
            uint owner = 0;
            double best = -1.0;
            foreach (KeyValuePair<uint, double> candidate in owners)
            {
                if (candidate.Value > best || (candidate.Value == best && candidate.Key < owner))
                {
                    best = candidate.Value;
                    owner = candidate.Key;
                }
            }
            Vector3 position = ProjectOnTriangle(scene, nearestTriangle, centroid);
            return new BakeSurfel
            {
                position = position,
                normal = Vector3.Normalize(normal),
                radius = MathF.Sqrt(totalArea / MathF.PI),
                albedo = albedo / totalArea,
                emission = emission / totalArea,
                owner = owner,
                page = PageAddress.CoordOf(position),
            };
        }

        static Vector3 ProjectOnTriangle(BakeScene scene, int triangle, Vector3 point)
        {
            Vector3 a = scene.positions[scene.indices[3 * triangle]];
            Vector3 normal = scene.TriangleNormal(triangle);
            return point - normal * Vector3.Dot(point - a, normal);
        }
    }
}
