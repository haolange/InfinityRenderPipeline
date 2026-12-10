using System;
using System.Numerics;

namespace InfinityTech.Rendering.GlobalIllumination.Editor
{
    // Deterministic direction sets of the baker.
    public static class BakeSampling
    {
        // Cosine-weighted directions about a normal: Fibonacci points on the unit disc lifted to the hemisphere.
        public static Vector3 CosineHemisphere(int index, int count, Vector3 normal)
        {
            float radius = MathF.Sqrt((index + 0.5f) / count);
            float phi = index * ProbeDirections.GoldenAngle;
            var local = new Vector3(radius * MathF.Cos(phi), radius * MathF.Sin(phi), MathF.Sqrt(MathF.Max(0.0f, 1.0f - radius * radius)));
            Basis(normal, out Vector3 tangent, out Vector3 bitangent);
            return Vector3.Normalize(tangent * local.X + bitangent * local.Y + normal * local.Z);
        }

        public static void Basis(Vector3 normal, out Vector3 tangent, out Vector3 bitangent)
        {
            Vector3 up = MathF.Abs(normal.Y) < 0.999f ? Vector3.UnitY : Vector3.UnitX;
            tangent = Vector3.Normalize(Vector3.Cross(up, normal));
            bitangent = Vector3.Cross(normal, tangent);
        }

        // The 26 neighbour directions of a cell (faces, edges, corners), normalized.
        public static Vector3 Neighbour(int index)
        {
            int k = index < 13 ? index : index + 1;
            return Vector3.Normalize(new Vector3(k % 3 - 1, k / 3 % 3 - 1, k / 9 - 1));
        }

        // Octahedral direction of a texel center of an n x n map (the probe depth layout).
        public static Vector3 Octahedral(int x, int y, int n)
        {
            float u = (x + 0.5f) / n * 2.0f - 1.0f;
            float v = (y + 0.5f) / n * 2.0f - 1.0f;
            var d = new Vector3(u, v, 1.0f - MathF.Abs(u) - MathF.Abs(v));
            if (d.Z < 0.0f)
            {
                float ux = (1.0f - MathF.Abs(d.Y)) * MathF.Sign(d.X);
                float uy = (1.0f - MathF.Abs(d.X)) * MathF.Sign(d.Y);
                d.X = ux;
                d.Y = uy;
            }
            return Vector3.Normalize(d);
        }

        // An octahedral texel jittered inside its footprint for a sub-sample s of count.
        public static Vector3 OctahedralSample(int x, int y, int n, int s, int count)
        {
            float jitterU = ((s % 4) + 0.5f) / 4.0f - 0.5f;
            float jitterV = ((s / 4 % 4) + 0.5f) / 4.0f - 0.5f;
            float u = (x + 0.5f + jitterU) / n * 2.0f - 1.0f;
            float v = (y + 0.5f + jitterV) / n * 2.0f - 1.0f;
            var d = new Vector3(u, v, 1.0f - MathF.Abs(u) - MathF.Abs(v));
            if (d.Z < 0.0f)
            {
                float ux = (1.0f - MathF.Abs(d.Y)) * MathF.Sign(d.X);
                float uy = (1.0f - MathF.Abs(d.X)) * MathF.Sign(d.Y);
                d.X = ux;
                d.Y = uy;
            }
            return Vector3.Normalize(d);
        }
    }
}
