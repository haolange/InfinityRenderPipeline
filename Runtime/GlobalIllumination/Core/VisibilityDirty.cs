using System;
using System.Numerics;

namespace InfinityTech.Rendering.GlobalIllumination
{
    /// <summary>
    /// Whether a changed occluder box can change a light's visibility anywhere in a page: whether it may meet the region
    /// between the page and the light (the convex hull of the page box and the light's source for a local light; the page
    /// box swept toward a directional light, widened by its angular radius). The test is conservative: it may report a box
    /// that casts nothing on the page, never miss one that does.
    /// </summary>
    public static class VisibilityDirty
    {
        /// <param name="sourceRadius">The radius of the light's source (0 for a point).</param>
        public static bool AffectsLocal(Vector3 lightPosition, float sourceRadius, Vector3 pageMin, Vector3 pageMax, Vector3 occluderMin, Vector3 occluderMax)
        {
            Vector3 radius = new Vector3(sourceRadius);
            Vector3 hullMin = Vector3.Min(pageMin, lightPosition - radius);
            Vector3 hullMax = Vector3.Max(pageMax, lightPosition + radius);
            return Overlaps(hullMin, hullMax, occluderMin, occluderMax);
        }

        /// <param name="towardLight">Unit direction from the scene to the light.</param>
        /// <param name="angularRadius">The light's angular radius (radians).</param>
        public static bool AffectsDirectional(Vector3 towardLight, float angularRadius, Vector3 pageMin, Vector3 pageMax, Vector3 occluderMin, Vector3 occluderMax)
        {
            // The occluder must lie, at least partly, on the light's side of the page's farthest point from the light.
            Interval(towardLight, pageMin, pageMax, out float pageLow, out _);
            Interval(towardLight, occluderMin, occluderMax, out _, out float occluderHigh);
            if (occluderHigh < pageLow)
            {
                return false;
            }
            // Across the light's direction the occluder's shadow covers its projection widened by the penumbra over the
            // distance it stands from the page; overlap on two axes spanning the plane is necessary for overlap of the
            // projections, so testing them keeps the answer conservative.
            Vector3 u = Vector3.Normalize(Vector3.Cross(towardLight, MathF.Abs(towardLight.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX));
            Vector3 v = Vector3.Cross(towardLight, u);
            float widen = (occluderHigh - pageLow) * MathF.Tan(Math.Clamp(angularRadius, 0.0f, 1.4f));
            return OverlapsAlong(u, widen, pageMin, pageMax, occluderMin, occluderMax) && OverlapsAlong(v, widen, pageMin, pageMax, occluderMin, occluderMax);
        }

        private static bool OverlapsAlong(Vector3 axis, float widen, Vector3 aMin, Vector3 aMax, Vector3 bMin, Vector3 bMax)
        {
            Interval(axis, aMin, aMax, out float aLow, out float aHigh);
            Interval(axis, bMin, bMax, out float bLow, out float bHigh);
            return bLow - widen <= aHigh && bHigh + widen >= aLow;
        }

        // The projection of a box on an axis.
        private static void Interval(Vector3 axis, Vector3 min, Vector3 max, out float low, out float high)
        {
            Vector3 center = (min + max) * 0.5f;
            Vector3 extent = (max - min) * 0.5f;
            float c = Vector3.Dot(axis, center);
            float r = MathF.Abs(axis.X) * extent.X + MathF.Abs(axis.Y) * extent.Y + MathF.Abs(axis.Z) * extent.Z;
            low = c - r;
            high = c + r;
        }

        private static bool Overlaps(Vector3 aMin, Vector3 aMax, Vector3 bMin, Vector3 bMax)
            => aMin.X <= bMax.X && aMax.X >= bMin.X && aMin.Y <= bMax.Y && aMax.Y >= bMin.Y && aMin.Z <= bMax.Z && aMax.Z >= bMin.Z;
    }
}
