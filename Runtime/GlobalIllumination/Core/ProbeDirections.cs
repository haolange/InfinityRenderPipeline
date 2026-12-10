using System;
using System.Numerics;

namespace InfinityTech.Rendering.GlobalIllumination
{
    /// <summary>
    /// The gather directions of a probe: N Fibonacci directions of equal solid angle, turned by one of eight fixed rotations
    /// that the probe's world lattice coordinate selects, so neighbouring probes sample different directions while every
    /// copy of a shared probe (a brick face repeats its neighbour's probes) samples the same ones. GlobalIlluminationSampling
    /// .hlsl evaluates the same formulas.
    /// </summary>
    public static class ProbeDirections
    {
        public const int RotationCount = 8;
        // pi (3 - sqrt 5): the golden angle.
        public const float GoldenAngle = 2.39996322972865332f;

        public static Vector3 Fibonacci(int index, int count)
        {
            float z = 1.0f - (2.0f * index + 1.0f) / count;
            float radius = MathF.Sqrt(MathF.Max(0.0f, 1.0f - z * z));
            float phi = index * GoldenAngle;
            return new Vector3(radius * MathF.Cos(phi), radius * MathF.Sin(phi), z);
        }

        // Rotation k turns by the angle golden * (k + 1) about the axis Fibonacci(k, RotationCount); rotation 0 is not the
        // identity, so no probe samples the raw spiral.
        public static Vector3 Rotate(Vector3 direction, int rotation)
        {
            Vector3 axis = Fibonacci(rotation, RotationCount);
            float angle = GoldenAngle * (rotation + 1);
            float cos = MathF.Cos(angle), sin = MathF.Sin(angle);
            // Rodrigues.
            return direction * cos + Vector3.Cross(axis, direction) * sin + axis * (Vector3.Dot(axis, direction) * (1.0f - cos));
        }

        public static Vector3 Direction(int index, int count, int rotation) => Rotate(Fibonacci(index, count), rotation);

        // The rotation of the probe at an integer coordinate of the finest probe lattice (position / finest spacing).
        public static int RotationOf(int x, int y, int z)
        {
            uint hash = unchecked((uint)x * 73856093u ^ (uint)y * 19349663u ^ (uint)z * 83492791u);
            // Murmur3 finalizer.
            hash ^= hash >> 16;
            hash = unchecked(hash * 0x85EBCA6Bu);
            hash ^= hash >> 13;
            hash = unchecked(hash * 0xC2B2AE35u);
            hash ^= hash >> 16;
            return (int)(hash & (RotationCount - 1));
        }
    }
}
