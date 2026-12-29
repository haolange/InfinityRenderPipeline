using System;
using System.Collections.Generic;
using System.Numerics;

namespace InfinityTech.Rendering.GlobalIllumination.Editor
{
    /// <summary>
    /// The cooked visibility of every shadow-casting light at every surfel: the fraction of shadow rays from the surfel
    /// (offset half its radius along its normal) that reach the light, area-like lights with more rays spread over the source
    /// (SampleTarget, the rule of the runtime ray producer).
    /// Only occluders block a ray (BakeSurface.Occludes: a shadow-casting surface the light's culling mask and caster layers
    /// take), and a ray passes at most four excluded surfaces, as the runtime ray producer does.
    /// A light that casts no shadow stores no values (its runs are constant), and a local light whose range does not touch the
    /// page has no run (the runtime creates runs by the same rule). The runtime's visibility backends produce the same
    /// quantity into the same cache; a cooked run is its initial value.
    /// </summary>
    public static class VisibilityBake
    {
        private const float DirectionalShadowDistance = 1e5f;
        private const int FilterPasses = 4;

        // R2 sequence: ray r's point in the unit square.
        private static Vector2 Sample(int index)
        {
            float x = 0.5f + 0.7548776662f * index, y = 0.5f + 0.5698402910f * index;
            return new Vector2(x - MathF.Floor(x), y - MathF.Floor(y));
        }

        // A point on the emitter, or a direction for a directional or a collimated light, for one sample: LightSampleTarget of
        // GlobalIlluminationVisibility.urtshader.
        private static void SampleTarget(in BakeLight light, Vector3 position, Vector2 u, out Vector3 direction, out float distance)
        {
            float radius = light.size * MathF.Sqrt(u.X), phi = 6.2831853f * u.Y;
            float x = radius * MathF.Cos(phi), y = radius * MathF.Sin(phi);
            if (light.kind == EBakeLightKind.Directional)
            {
                Vector3 axis = -light.direction;
                Vector3 tangent = Vector3.Normalize(MathF.Abs(axis.Y) < 0.99f ? Vector3.Cross(axis, Vector3.UnitY) : Vector3.Cross(axis, Vector3.UnitX));
                direction = Vector3.Normalize(axis + tangent * x + Vector3.Cross(axis, tangent) * y);
                // A directional shadow reaches across the whole scene.
                distance = DirectionalShadowDistance;
                return;
            }
            if (light.collimated)
            {
                direction = -light.direction;
                distance = MathF.Max(Vector3.Dot(position - light.position, light.direction), 0.0f);
                return;
            }
            if (light.rectangle.X > 0.0f && light.rectangle.Y > 0.0f)
            {
                x = (u.X - 0.5f) * light.rectangle.X;
                y = (u.Y - 0.5f) * light.rectangle.Y;
            }
            Vector3 toTarget = light.position + light.right * x + Vector3.Cross(light.direction, light.right) * y - position;
            distance = toTarget.Length();
            direction = toTarget / MathF.Max(distance, 1e-5f);
        }

        private static bool Blocked(BakeScene scene, IRayCaster caster, in BakeLight light, Vector3 origin, Vector3 direction, float distance)
        {
            float start = 0.0f;
            for (int attempt = 0; attempt < FilterPasses; ++attempt)
            {
                if (!caster.TraceClosest(origin + direction * start, direction, distance - start, out RayHit hit))
                {
                    return false;
                }
                if (scene.surfaces[hit.triangle].Occludes(light))
                {
                    return true;
                }
                start += hit.distance + 1e-3f;
                if (start >= distance)
                {
                    return false;
                }
            }
            return false;
        }

        public static void Bake(BakeScene scene, List<BakePage> pages, IRayCaster caster, in BakeSettings settings)
        {
            foreach (BakePage page in pages)
            {
                page.visibility.Clear();
                page.lightReaches.Clear();
                Vector3 pageMin = PageAddress.OriginOf(page.coord);
                Vector3 pageMax = pageMin + new Vector3(PageAddress.PageSize);
                foreach (BakeLight light in scene.lights)
                {
                    Vector3 outside = Vector3.Max(Vector3.Max(pageMin - light.position, light.position - pageMax), Vector3.Zero);
                    bool reaches = light.kind == EBakeLightKind.Directional || outside.LengthSquared() <= light.range * light.range;
                    page.lightReaches.Add(reaches);
                    if (!light.castShadows || !reaches)
                    {
                        page.visibility.Add(null);
                        continue;
                    }
                    var values = new byte[page.surfels.Count];
                    int rays = light.size > 0.0f || light.rectangle.X > 0.0f ? settings.areaVisibilityRays : 1;
                    for (int s = 0; s < values.Length; ++s)
                    {
                        BakeSurfel surfel = page.surfels[s];
                        Vector3 origin = surfel.position + surfel.normal * (0.5f * surfel.radius + 1e-3f);
                        int lit = 0;
                        for (int r = 0; r < rays; ++r)
                        {
                            SampleTarget(light, origin, Sample(r), out Vector3 direction, out float distance);
                            lit += distance <= 1e-3f || !Blocked(scene, caster, light, origin, direction, distance - 1e-3f) ? 1 : 0;
                        }
                        values[s] = (byte)Math.Clamp((int)MathF.Round(lit * 255.0f / rays), 0, 255);
                    }
                    page.visibility.Add(values);
                }
            }
        }
    }
}
