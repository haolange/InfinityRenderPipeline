using System;
using System.Numerics;

namespace InfinityTech.Rendering.GlobalIllumination
{
    // Unit directions as octahedral coordinates in [-1, 1]^2 (EncodeOctahedral and DecodeOctahedral in
    // GlobalIlluminationCommon.hlsl).
    public static class Octahedral
    {
        public static Vector2 Encode(Vector3 n)
        {
            n /= MathF.Abs(n.X) + MathF.Abs(n.Y) + MathF.Abs(n.Z);
            return n.Z >= 0.0f ? new Vector2(n.X, n.Y) : Fold(n.X, n.Y);
        }

        public static Vector3 Decode(Vector2 e)
        {
            float z = 1.0f - MathF.Abs(e.X) - MathF.Abs(e.Y);
            Vector2 xy = z >= 0.0f ? e : Fold(e.X, e.Y);
            return Vector3.Normalize(new Vector3(xy, z));
        }

        private static Vector2 Fold(float x, float y) => new Vector2((1.0f - MathF.Abs(y)) * (x >= 0.0f ? 1.0f : -1.0f), (1.0f - MathF.Abs(x)) * (y >= 0.0f ? 1.0f : -1.0f));
    }
}
