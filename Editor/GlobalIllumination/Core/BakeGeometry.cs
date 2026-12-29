using System;
using System.Numerics;

namespace InfinityTech.Rendering.GlobalIllumination.Editor
{
    /// <summary>Geometry helpers of the baker.</summary>
    public static class BakeGeometry
    {
        // A triangle clipped by the six planes of a box has at most nine vertices.
        public const int MaxClippedVertices = 9;

        /// <summary>
        /// Clips a triangle to an axis-aligned box (Sutherland-Hodgman, one plane at a time) into a convex polygon in the
        /// triangle's winding. Returns its vertex count (0 when the triangle lies outside); output holds MaxClippedVertices.
        /// </summary>
        public static int ClipTriangle(Vector3 a, Vector3 b, Vector3 c, Vector3 min, Vector3 max, Span<Vector3> output)
        {
            Span<Vector3> scratch = stackalloc Vector3[MaxClippedVertices];
            output[0] = a;
            output[1] = b;
            output[2] = c;
            int count = 3;
            for (int axis = 0; axis < 3 && count > 0; ++axis)
            {
                count = ClipPlane(output, count, scratch, axis, Component(min, axis), 1.0f);
                count = ClipPlane(scratch, count, output, axis, Component(max, axis), -1.0f);
            }
            return count;
        }

        // Keeps the side where sign * (p[axis] - bound) >= 0.
        private static int ClipPlane(Span<Vector3> input, int count, Span<Vector3> output, int axis, float bound, float sign)
        {
            int written = 0;
            for (int i = 0; i < count; ++i)
            {
                Vector3 current = input[i], next = input[(i + 1) % count];
                float currentSide = sign * (Component(current, axis) - bound), nextSide = sign * (Component(next, axis) - bound);
                if (currentSide >= 0.0f)
                {
                    output[written++] = current;
                }
                if ((currentSide >= 0.0f) != (nextSide >= 0.0f))
                {
                    output[written++] = current + (next - current) * (currentSide / (currentSide - nextSide));
                }
            }
            return written;
        }

        private static float Component(Vector3 value, int axis) => axis == 0 ? value.X : axis == 1 ? value.Y : value.Z;
    }
}
