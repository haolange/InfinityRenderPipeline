using System;
using System.Collections.Generic;
using System.Numerics;

namespace InfinityTech.Rendering.GlobalIllumination.Editor
{
    /// <summary>
    /// A CPU bounding volume hierarchy over the bake scene's triangles (median split on the longest axis, four triangles per
    /// leaf) with Moller-Trumbore intersection. The reference for the baker's stages and for the tests.
    /// </summary>
    public sealed class BvhRayCaster : IRayCaster
    {
        private const float IntersectionTolerance = 1e-6f;

        private struct Node
        {
            public Vector3 min, max;
            // Leaf: first triangle (in m_Order) and count; inner: left child index, count 0 (right is left + 1).
            public int first, count;
        }

        private readonly BakeScene m_Scene;
        private readonly List<Node> m_Nodes = new List<Node>();
        private readonly int[] m_Order;
        private readonly Vector3[] m_Centroids;

        public BvhRayCaster(BakeScene scene)
        {
            m_Scene = scene;
            int count = scene.triangleCount;
            m_Order = new int[count];
            m_Centroids = new Vector3[count];
            for (int i = 0; i < count; ++i)
            {
                m_Order[i] = i;
                Corners(i, out Vector3 a, out Vector3 b, out Vector3 c);
                m_Centroids[i] = (a + b + c) / 3.0f;
            }
            if (count > 0)
            {
                Build(0, count);
            }
        }

        private void Corners(int triangle, out Vector3 a, out Vector3 b, out Vector3 c)
        {
            a = m_Scene.positions[m_Scene.indices[3 * triangle]];
            b = m_Scene.positions[m_Scene.indices[3 * triangle + 1]];
            c = m_Scene.positions[m_Scene.indices[3 * triangle + 2]];
        }

        private int Build(int first, int count)
        {
            var min = new Vector3(float.MaxValue);
            var max = new Vector3(float.MinValue);
            for (int i = first; i < first + count; ++i)
            {
                Corners(m_Order[i], out Vector3 a, out Vector3 b, out Vector3 c);
                min = Vector3.Min(min, Vector3.Min(a, Vector3.Min(b, c)));
                max = Vector3.Max(max, Vector3.Max(a, Vector3.Max(b, c)));
            }
            int index = m_Nodes.Count;
            m_Nodes.Add(new Node { min = min, max = max, first = first, count = count });
            if (count <= 4)
            {
                return index;
            }
            Vector3 extent = max - min;
            int axis = extent.X > extent.Y ? (extent.X > extent.Z ? 0 : 2) : (extent.Y > extent.Z ? 1 : 2);
            Array.Sort(m_Order, first, count, Comparer<int>.Create((l, r) => Axis(m_Centroids[l], axis).CompareTo(Axis(m_Centroids[r], axis))));
            int half = count / 2;
            // Children are allocated as a consecutive pair: reserve the left slot, then build both.
            int left = m_Nodes.Count;
            m_Nodes.Add(default);
            m_Nodes.Add(default);
            BuildInto(left, first, half);
            BuildInto(left + 1, first + half, count - half);
            m_Nodes[index] = new Node { min = min, max = max, first = left, count = 0 };
            return index;
        }

        private void BuildInto(int slot, int first, int count)
        {
            int built = Build(first, count);
            m_Nodes[slot] = m_Nodes[built];
        }

        private static float Axis(Vector3 v, int axis) => axis == 0 ? v.X : axis == 1 ? v.Y : v.Z;

        public bool TraceClosest(Vector3 origin, Vector3 direction, float maxDistance, out RayHit hit)
        {
            hit = default;
            hit.distance = maxDistance;
            hit.triangle = -1;
            Traverse(origin, direction, ref hit, false);
            return hit.triangle >= 0;
        }

        public bool TraceAny(Vector3 origin, Vector3 direction, float maxDistance)
        {
            var hit = new RayHit { distance = maxDistance, triangle = -1 };
            Traverse(origin, direction, ref hit, true);
            return hit.triangle >= 0;
        }

        private void Traverse(Vector3 origin, Vector3 direction, ref RayHit hit, bool any)
        {
            if (m_Nodes.Count == 0)
            {
                return;
            }
            Vector3 inverse = new Vector3(1.0f / direction.X, 1.0f / direction.Y, 1.0f / direction.Z);
            Span<int> stack = stackalloc int[64];
            int top = 0;
            stack[top++] = 0;
            while (top > 0)
            {
                Node node = m_Nodes[stack[--top]];
                if (!HitsBox(origin, inverse, node.min, node.max, hit.distance))
                {
                    continue;
                }
                if (node.count == 0)
                {
                    stack[top++] = node.first;
                    stack[top++] = node.first + 1;
                    continue;
                }
                for (int i = node.first; i < node.first + node.count; ++i)
                {
                    int triangle = m_Order[i];
                    if (Intersect(triangle, origin, direction, hit.distance, out float t, out Vector3 normal))
                    {
                        BakeSurface surface = m_Scene.surfaces[triangle];
                        bool front = Vector3.Dot(normal, direction) < 0.0f;
                        hit.distance = t;
                        hit.triangle = triangle;
                        hit.frontFace = front || surface.doubleSided;
                        hit.position = origin + direction * t;
                        hit.normal = front ? normal : -normal;
                        hit.owner = surface.owner;
                        if (any)
                        {
                            return;
                        }
                    }
                }
            }
        }

        // Slab test, one axis at a time. A ray parallel to an axis has an infinite inverse there: it hits the slab when its
        // origin lies within it (bounds included), and never through the 0 * infinity a vectorized form would compute for an
        // origin exactly on a bound, which is where lattice-aligned probes and grid-snapped geometry meet.
        private static bool HitsBox(Vector3 origin, Vector3 inverse, Vector3 min, Vector3 max, float maxDistance)
        {
            float enter = 0.0f, exit = maxDistance;
            return Slab(origin.X, inverse.X, min.X, max.X, ref enter, ref exit)
                && Slab(origin.Y, inverse.Y, min.Y, max.Y, ref enter, ref exit)
                && Slab(origin.Z, inverse.Z, min.Z, max.Z, ref enter, ref exit);
        }

        private static bool Slab(float origin, float inverse, float min, float max, ref float enter, ref float exit)
        {
            if (float.IsInfinity(inverse))
            {
                return origin >= min && origin <= max;
            }
            float t0 = (min - origin) * inverse, t1 = (max - origin) * inverse;
            if (t0 > t1)
            {
                (t0, t1) = (t1, t0);
            }
            enter = MathF.Max(enter, t0);
            exit = MathF.Min(exit, t1);
            // A ray crossing a shared edge can round the two slab distances to opposite sides of the same point.
            return enter <= exit + IntersectionTolerance * MathF.Max(1.0f, MathF.Abs(enter));
        }

        private bool Intersect(int triangle, Vector3 origin, Vector3 direction, float maxDistance, out float t, out Vector3 normal)
        {
            Corners(triangle, out Vector3 a, out Vector3 b, out Vector3 c);
            Vector3 e1 = b - a, e2 = c - a;
            normal = Vector3.Normalize(Vector3.Cross(e1, e2));
            Vector3 p = Vector3.Cross(direction, e2);
            float determinant = Vector3.Dot(e1, p);
            t = 0.0f;
            if (MathF.Abs(determinant) < 1e-12f)
            {
                return false;
            }
            float inverse = 1.0f / determinant;
            Vector3 s = origin - a;
            float u = Vector3.Dot(s, p) * inverse;
            if (u < -IntersectionTolerance || u > 1.0f + IntersectionTolerance)
            {
                return false;
            }
            Vector3 q = Vector3.Cross(s, e1);
            float v = Vector3.Dot(direction, q) * inverse;
            if (v < -IntersectionTolerance || u + v > 1.0f + IntersectionTolerance)
            {
                return false;
            }
            t = Vector3.Dot(e2, q) * inverse;
            return t > 1e-5f && t < maxDistance;
        }
    }
}
